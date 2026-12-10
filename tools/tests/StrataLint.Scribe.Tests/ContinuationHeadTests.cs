using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ContinuationHeadTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("continuation-").FullName;
    private const string Flight = "aabbccddeeff001122334455";
    private string Head => Path.Combine(root, "head.md");

    public ContinuationHeadTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "briefs"));
        Git("init", "--quiet");
        Git("remote", "add", "origin", "https://github.com/example/research.git");
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = Process.Start(info)!;
        child.WaitForExit();
        Assert.Equal(0, child.ExitCode);
    }

    private void Envelope(string attempt, object payload)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "flights", Flight, "attempt-" + attempt));
        File.WriteAllText(Path.Combine(folder.FullName, "result.json"), JsonSerializer.Serialize(payload));
    }

    private (int Code, string Output, string Error) Run(params string[] extra)
    {
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_CONTINUATION_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] { "continuation-head", "example", "21288", "r2", Flight, "worktree", "head.md" }.Concat(extra))
            info.ArgumentList.Add(arg);
        info.Environment["OP_SCRATCH"] = root;
        info.Environment["SSHX_HOME"] = Path.Combine(root, "flights");
        info.Environment.Remove("OP_NAME_PREFIX");
        using var child = Process.Start(info)!;
        string output = child.StandardOutput.ReadToEnd(), error = child.StandardError.ReadToEnd();
        child.WaitForExit();
        return (child.ExitCode, output, error);
    }

    [Fact]
    public void LatestNumericEnvelopePreservesUnicodeLimitsAndSessionSweep()
    {
        Envelope("2", new { });
        Envelope("١٠", new { conclusion = new { blocking_findings = new[] { new
        {
            locations = string.Concat(Enumerable.Repeat("🌙", 301)),
            compiled_route = string.Concat(Enumerable.Repeat("🌊", 501)),
            evidence = "fallback", claim = new[] { "Keep {{lane}} literal", "α" }, fix = "Repair"
        } } } });
        File.WriteAllText(Path.Combine(root,"briefs","self-sweep-block.md"),"session sweep\r\n");
        var result = Run("D5/Owner.one", "D5/Owner.two");
        Assert.True(result.Code == 0, result.Error);
        Assert.Equal("CONT_HEAD_OK 1 head.md\n",result.Output);
        string text = File.ReadAllText(Head);
        Assert.Contains(string.Concat(Enumerable.Repeat("🌙", 300)) + "`.**", text, StringComparison.Ordinal);
        Assert.Contains(string.Concat(Enumerable.Repeat("🌊", 500)) + "; adapt only", text, StringComparison.Ordinal);
        Assert.Contains("[\"Keep {{lane}} literal\", \"α\"]", text, StringComparison.Ordinal);
        Assert.Contains("the touched owners `D5/Owner.one`, `D5/Owner.two` included", text, StringComparison.Ordinal);
        Assert.EndsWith("session sweep\n\n---\n\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingAndMalformedResultsPreserveExistingHead()
    {
        File.WriteAllText(Head, "earlier");
        Assert.Equal(11, Run().Code);
        Envelope("12", new { conclusion = new { blocking_findings = new[] { "malformed" } } });
        Assert.Equal(13, Run().Code);
        Assert.Equal("earlier", File.ReadAllText(Head));
    }

    [Fact]
    public void EmptyFindingsStillReceiveTheDefaultSweep()
    {
        Envelope("1", new { conclusion = new { blocking_findings = Array.Empty<object>() } });
        var run = Run();
        Assert.True(run.Code == 0, run.Error);
        string text = File.ReadAllText(Head);
        Assert.Contains("0 mirror findings",text,StringComparison.Ordinal);
        Assert.Contains("Every helper theorem and every closed local",text,StringComparison.Ordinal);
        Assert.DoesNotContain("the touched owners `",text,StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
