using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ReviewRevisionsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("review-revisions-").FullName;
    private string Goal => Path.Combine(root, "briefs", "goal-artifact.yaml");
    private const string Empty = "\nrevisions: []\n";

    public ReviewRevisionsTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Goal)!);
        File.WriteAllText(Goal, "GoalArtifact:\r\n  revisions:\r\n    - λ __ROLE__\r\nmarker\r\n\r\n");
    }

    private (int Exit, string Output, string Error) Run(params string[] files)
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_REVISIONS_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (installed is null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("apply-review-revisions");
        foreach (string file in files) info.ArgumentList.Add(file);
        info.Environment["OP_SCRATCH"] = root;
        info.Environment.Remove("OP_NAME_PREFIX");
        using var process = Process.Start(info)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    [Fact]
    public void RewritesEveryCompleteCarrierParagraphAndOnlyTheFirstEmptyRevisionList()
    {
        string file = Path.Combine(root, "seat.md");
        const string paragraph = "**Carrier composition and its fallback.** note\nwith no fallback evidence.";
        File.WriteAllText(file, paragraph + Empty + "---" + Empty + paragraph + "\nCarrier composition and its fallback\nVerification seats are codex-cli only\n");
        Assert.Equal((0, "seat.md changed old_para_left 1 verification_layout 1\n", ""), Run("seat.md"));
        string body = File.ReadAllText(file);
        Assert.Contains("revisions:\n  - λ __ROLE__\nmarker\n---" + Empty, body);
        Assert.Equal(2, body.Split("**Carrier composition.**").Length - 1);
    }

    [Fact]
    public void AFailedLaterInputPreservesEarlierWritesAndMissingRevisionsLeaveAllInputsIntact()
    {
        string file = Path.Combine(root, "first.md");
        File.WriteAllText(file, Empty);
        var missing = Run("first.md", "absent.md");
        Assert.Equal(11, missing.Exit);
        Assert.StartsWith("first.md changed", missing.Output);
        string updated = File.ReadAllText(file);
        Assert.Contains("λ", updated);
        File.WriteAllText(Goal, "no revisions\n");
        var noList = Run("first.md");
        Assert.Equal((13, "", "BRIEF_INVALID_INPUT ValueError: substring not found\n"), noList);
        Assert.Equal(updated, File.ReadAllText(file));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
