using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class MirrorFindingsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("mirror-findings-").FullName;
    private string Briefs => Path.Combine(root, "scratch", "briefs");
    private string Source => Path.Combine(Briefs, "impl-op-w1-q.stageB.md");
    private string Output => Path.Combine(Briefs, "impl-op-w1-q.stageB.filled.md");

    public MirrorFindingsTests() => Directory.CreateDirectory(Briefs);

    private (int Exit, string Output, string Error) Run(string json)
    {
        File.WriteAllText(Path.Combine(root, "result.json"), json);
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_MIRROR_FINDINGS_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (installed is null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] { "fill-mirror-fixes", "scratch", "q", "result.json" }) info.ArgumentList.Add(arg);
        info.Environment.Remove("OP_NAME_PREFIX");
        using var child = Process.Start(info)!;
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(), stderr = child.StandardError.ReadToEndAsync();
        child.WaitForExit();
        return (child.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    [Fact]
    public void PreservesTheOrderAndUnicodeOfTheActualFindingsEnvelope()
    {
        File.WriteAllText(Source, "## Stage B\r\n<<MIRROR_FIXES>>\r\n## End\r\n");
        const string envelope = """
            {"conclusion":{"verdict":"reject","blocking_findings":[{"file_line":"L:9","claim":"β","fix":"🔬"},"next"],
            "advisory_findings":[{"title":"🥳","values":[true,null,2.0]},"later"]}}
            """;
        Assert.Equal((0, "verdict reject blocking 2 advisory 2 -> impl-op-w1-q.stageB.filled.md\n", ""), Run(envelope));
        string result = File.ReadAllText(Output);
        Assert.Contains("1. [L:9] β → FIX: 🔬\n2. next\n", result);
        Assert.EndsWith("Advisory (fix if cheap): {\"title\": \"🥳\", \"values\": [true, null, 2.0]} | later\n## End\n", result);
        Assert.Equal("## Stage B\r\n<<MIRROR_FIXES>>\r\n## End\r\n", File.ReadAllText(Source));
    }

    [Theory]
    [InlineData("no placeholder")]
    [InlineData("<<MIRROR_FIXES>><<MIRROR_FIXES>>")]
    public void RejectsMissingOrRepeatedPlaceholderBeforeOverwriting(string input)
    {
        File.WriteAllText(Source,input);
        File.WriteAllText(Output,"previous");
        var result = Run("""{"verdict":"approve"}""");
        Assert.Equal(13, result.Exit);
        Assert.Equal("",result.Output);
        Assert.StartsWith("BRIEF_INVALID_INPUT",result.Error);
        Assert.Equal("previous",File.ReadAllText(Output));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
