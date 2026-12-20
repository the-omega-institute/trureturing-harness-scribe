using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ReworkBriefTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("research-rework-").FullName;
    private string Briefs => Path.Combine(root, "briefs");
    private string Spec => Path.Combine(root, "lanes", "rework-proof.json");
    private string Destination => Path.Combine(Briefs, "rework-proof.md");

    public ReworkBriefTests()
    {
        Directory.CreateDirectory(Briefs);
        Directory.CreateDirectory(Path.Combine(root, "lanes"));
        File.WriteAllText(Path.Combine(Briefs, "goal-artifact.yaml"), "goal: prove Ω\r\n");
        Git("init", "--quiet");
        Git("remote", "add", "origin", "https://github.com/example/research.git");
        WriteSpec(false);
    }

    private void WriteSpec(bool defect) => File.WriteAllText(Spec, JsonSerializer.Serialize(new
    {
        lane = "proof", pr = 77, head = new string('a', 40), branch = "research", worktree = root,
        module = "D5/S1/Proof", gid = "D5.S1.Proof.answer", fixes = "{{next_round}} remains literal 😀",
        standing_rows = new[] { "first", "second" }, tally_line = "tally", next_layout_line = "HEAD",
        next_round = 2, commit_source = "source", commit_builder = "builder", mathematical_defect = defect
    }));

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var git = Process.Start(info)!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }

    private (int Code, string Output, string Error) Run(params string[] args)
    {
        string? published = Environment.GetEnvironmentVariable("SCRIBE_REWORK_TEST_COMMAND");
        var info = new ProcessStartInfo(published ?? "dotnet")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (published == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("rework-brief");
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment["OP_SCRATCH"] = root;
        info.Environment.Remove("OP_NAME_PREFIX");
        using var child = Process.Start(info)!;
        string output = child.StandardOutput.ReadToEnd(), error = child.StandardError.ReadToEnd();
        child.WaitForExit();
        return (child.ExitCode, output, error);
    }

    [Fact]
    public void SessionBlocksAndFindingsKeepTheirOrderAndLiteralCharacters()
    {
        File.WriteAllText(Path.Combine(Briefs, "actions-cache-block.md"), "cache <PR>\r\n");
        File.WriteAllText(Path.Combine(Briefs, "rework-mirror-block.md"), "my mirror block\n");
        var run = Run(Spec);
        Assert.True(run.Code == 0, run.Error);
        string text = File.ReadAllText(Destination);
        Assert.Contains("goal: prove Ω\n", text, StringComparison.Ordinal);
        Assert.Contains("{{next_round}} remains literal 😀", text, StringComparison.Ordinal);
        Assert.Contains("first\nsecond", text, StringComparison.Ordinal);
        Assert.Contains("cache 77\n", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("cache 77", StringComparison.Ordinal) < text.IndexOf("my mirror block", StringComparison.Ordinal));
        Assert.StartsWith(Destination + " ", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheThirdRedoRequiresAMathematicalFindingAndPreservesThePreviousBrief()
    {
        foreach (string round in new[] { "1", "2" })
            File.WriteAllText(Path.Combine(root, "lanes", $"rework-proof-r{round}.json"), "{}");
        File.WriteAllText(Destination, "previous review");
        var refusal = Run(Spec);
        Assert.Equal(13, refusal.Code);
        Assert.Contains("2 prior redo specs ['rework-proof-r1.json', 'rework-proof-r2.json']", refusal.Error, StringComparison.Ordinal);
        Assert.Equal("previous review", File.ReadAllText(Destination));
        WriteSpec(true);
        var run = Run(Spec);
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("after review round findings", File.ReadAllText(Destination), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingGoalAndBadArgumentsHaveDifferentPublicExitCodes()
    {
        File.Delete(Path.Combine(Briefs, "goal-artifact.yaml"));
        Assert.Equal(11, Run(Spec).Code);
        Assert.Equal(10, Run().Code);
        Assert.False(File.Exists(Destination));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
