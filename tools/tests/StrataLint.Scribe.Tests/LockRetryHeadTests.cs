using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class LockRetryHeadTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("lock-retry-").FullName;

    public LockRetryHeadTests()
    {
        Git("init", "--quiet");
        Git("remote", "add", "origin", "https://github.com/example/research.git");
        File.WriteAllText(Path.Combine(root, "previous.md"), "Earlier Ω\r\n");
        File.WriteAllText(Path.Combine(root, "rework-previous.md"), "Earlier Ω\r\n");
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private (int Code, string Output, string Error) Run(string json, string previous = "previous.md")
    {
        File.WriteAllText(Path.Combine(root, "result.json"), json);
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_LOCK_RETRY_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet") {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (var arg in new[] { "lock-retry-head", "sample", "r2", "result.json", ".", previous, "out.md" })
            info.ArgumentList.Add(arg);
        info.Environment["OP_SCRATCH"] = root;
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Fact]
    public void FirstNestedCommandSuppliesEveryDottedTarget()
    {
        string json = JsonSerializer.Serialize(new { conclusion = new { readings = new[] {
            "ordinary reading", "make lean LEAN_TARGETS=D5.Sample Reg.Other'; and more",
            "make lean LEAN_TARGETS=Later.Module" } } });
        var result = Run(json);
        Assert.True(result.Code == 0, result.Error);
        Assert.Equal("HEAD_OK sample r2 D5.Sample Reg.Other'\n", result.Output);
        string brief = File.ReadAllText(Path.Combine(root, "out.md"));
        Assert.Contains("git fetch origin dev && git merge --no-edit origin/dev", brief);
        Assert.EndsWith("Earlier Ω\n", brief);
    }

    [Fact]
    public void RefusesTheFirstMalformedAssignmentAndProtectsTheExistingOutput()
    {
        string file = Path.Combine(root, "out.md");
        File.WriteAllText(file, "prior");
        var result = Run("""{"conclusion":{"rows":["LEAN_TARGETS=D5.Valid Reg..Broken","LEAN_TARGETS=Later.Valid"]}}""");
        Assert.Equal(13, result.Code);
        Assert.Contains("NO_TARGETS:", result.Error);
        Assert.Equal("prior", File.ReadAllText(file));
        Assert.Equal(11, Run("""{"conclusion":{}}""", "missing.md").Code);
    }

    [Fact]
    public void ReworkKeepsItsCurrentHeadAndQuotedTargets()
    {
        var result = Run("""{"conclusion":{"log":{"line":"make lean LEAN_TARGETS='D5.Valid  Reg.Other' && make emit"}}}""", "rework-previous.md");
        Assert.True(result.Code == 0, result.Error);
        Assert.Equal("HEAD_OK sample r2 D5.Valid Reg.Other\n", result.Output);
        string brief = File.ReadAllText(Path.Combine(root, "out.md"));
        Assert.Contains("do not fast-forward, merge or rebase", brief);
    }

    public void Dispose() => Directory.Delete(root, true);
}
