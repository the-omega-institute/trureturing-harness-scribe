using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class MirrorContinuationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("mirror-cont-").FullName;

    public MirrorContinuationTests()
    {
        Git("init", "--quiet");
        Git("remote", "add", "origin", "https://github.com/example/research.git");
        File.WriteAllText(Path.Combine(root, "previous.md"), "Earlier Ω\r\n");
        File.WriteAllText(Path.Combine(root, "mirror.md"), "Checklist Ω\r\n");
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private const string Finding = """{"conclusion":{"verdict":"reject","blocking_findings":[{"file_line":"F.lean:4","claim":"Name\nvisibility","fix":{"private":true}}]}}""";

    private (int Code, string Output, string Error) Run(string json = Finding, string mirrorOut = "out-mirror.md")
    {
        File.WriteAllText(Path.Combine(root, "result.json"), json);
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_MIRROR_CONT_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet") {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] { "mirror-fix-continuation", "sample", "r2", "result.json", ".",
                   "previous.md", "mirror.md", "out.md", mirrorOut, "2", "D5.Sample" })
            info.ArgumentList.Add(arg);
        info.Environment["OP_SCRATCH"] = root;
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Fact]
    public void WritesBothDocumentsInFindingOrderAndPreservesEachRemainder()
    {
        var result = Run();
        Assert.True(result.Code == 0, result.Error);
        Assert.Equal("CONT_OK sample r2 1 D5.Sample\n", result.Output);
        string brief = File.ReadAllText(Path.Combine(root, "out.md"));
        Assert.Contains("Name visibility. Owner: ``. Fix: {\"private\": true}", brief);
        Assert.EndsWith("Earlier Ω\n", brief);
        Assert.EndsWith("Checklist Ω\n", File.ReadAllText(Path.Combine(root, "out-mirror.md")));
    }

    [Fact]
    public void RefusesInvalidFindingsAndAliasedDestinationsBeforeWriting()
    {
        string path = Path.Combine(root, "out.md");
        File.WriteAllText(path, "prior");
        Assert.Equal(13, Run(Finding.Replace("reject", "approve")).Code);
        string alias = Path.Combine(root, "alias");
        File.CreateSymbolicLink(alias, path);
        Assert.Equal(13, Run(mirrorOut: "alias").Code);
        Assert.Equal("prior", File.ReadAllText(path));
    }

    [Fact]
    public void KeepsTheFirstWriteWhenTheSecondDirectoryIsMissing()
    {
        Assert.Equal(11, Run(mirrorOut: "missing/out.md").Code);
        Assert.Contains("Stage A continuation r2", File.ReadAllText(Path.Combine(root, "out.md")));
    }

    public void Dispose() => Directory.Delete(root, true);
}
