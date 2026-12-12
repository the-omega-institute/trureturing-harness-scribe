using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ReviewPreparationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("review-round-").FullName;
    private readonly string main;
    private readonly string tree;
    private readonly string baseline;
    private readonly string pullHead;
    private readonly string remote;
    private string Briefs => Path.Combine(root, "scratch", "briefs");

    public ReviewPreparationTests()
    {
        main = Directory.CreateDirectory(Path.Combine(root, "main")).FullName;
        tree = Directory.CreateDirectory(Path.Combine(root, "tree")).FullName;
        remote = Path.Combine(root, "remote.git");
        Git(main, "init", "--quiet");
        Git(main, "remote", "add", "origin", "https://github.com/example/host.git");
        Git(tree, "init", "--quiet");
        Git(tree, "config", "user.email", "review@example.com");
        Git(tree, "config", "user.name", "Review fixture");
        Git(tree, "init", "--quiet", "--bare", remote);
        Git(tree, "remote", "add", "origin", remote);
        baseline = Commit("base");
        Git(tree, "update-ref", "refs/remotes/origin/dev", baseline);
        pullHead = Commit("reviewed");
        Git(tree, "push", "--quiet", "origin", "HEAD:refs/heads/review");
        Directory.CreateDirectory(Briefs);
        File.WriteAllText(Path.Combine(Briefs, "goal-artifact.yaml"), "GoalArtifact:\n  revisions:\n    - current review\n");
        File.WriteAllText(Path.Combine(Briefs, "review-readonly-block.md"), "\nLocal seat Ω\n");
        File.WriteAllText(Path.Combine(main, "target.md"), "target");
        string gh = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "bin")).FullName, "gh");
        File.WriteAllText(gh, "#!/bin/sh\ncase \" $* \" in *' headRefOid '*) echo \"$REVIEW_PR_HEAD\";; *' title '*) echo 'Fixture PR';; *) exit 1;; esac\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(gh, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static string Git(string cwd, params string[] args)
    {
        var i = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) i.ArgumentList.Add(arg);
        using var p = Process.Start(i)!;
        string text = p.StandardOutput.ReadToEnd();
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, error);
        return text.TrimEnd('\n', '\r');
    }

    private string Commit(string text)
    {
        File.WriteAllText(Path.Combine(tree, "review.txt"), text);
        Git(tree, "add", "review.txt");
        Git(tree, "commit", "--quiet", "-m", text);
        return Git(tree, "rev-parse", "HEAD");
    }

    private (int Code, string Output, string Error) Run(string head, string? round = null)
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_REVIEW_ROUND_TEST_COMMAND");
        var i = new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory = main, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (installed == null) i.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] { round == null ? "prepare-review-round" : "prepare-codex-reviews", "q", "17", "review", tree, "envelope", Path.Combine(main, "target.md"), round ?? "quality" })
            i.ArgumentList.Add(arg);
        i.Environment["PATH"] = Path.Combine(root, "bin") + Path.PathSeparator + i.Environment["PATH"];
        i.Environment["OP_SCRATCH"] = Path.Combine(root, "scratch");
        i.Environment["REVIEW_PR_HEAD"] = head;
        i.Environment.Remove("SCRIBE_REVIEW_REPOSITORY");
        i.Environment.Remove("OP_NAME_PREFIX");
        using var p = Process.Start(i)!;
        Task<string> stdout = p.StandardOutput.ReadToEndAsync(), stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    [Theory]
    [InlineData("002")]
    [InlineData("٢")]
    public void NumberedReviewsUseLocalSeatsAndTheSessionImportRule(string round)
    {
        File.WriteAllText(Path.Combine(Briefs, "mirror-import-rule-block.md"), "\r\nSession import guidance Ω\r\n");
        var result = Run(pullHead, round);
        Assert.Equal((0, ""), (result.Code, result.Error));
        foreach (string role in new[] { "architecture", "quality", "tests" })
        {
            string numbered = File.ReadAllText(Path.Combine(Briefs, $"review-q-{role}-r{round}.md"));
            Assert.Contains("Local seat Ω", numbered);
            Assert.EndsWith("\nSession import guidance Ω\n", numbered);
            Assert.DoesNotContain("keep the reply under 12,000 characters", numbered);
        }
        Assert.Equal(6, Directory.GetFiles(Briefs, "review-q-*.md").Length);
    }

    [Fact]
    public void DeclinesZeroRoundBeforeCallingThePreparation()
    {
        var result = Run(pullHead, "00");
        Assert.Equal((13, "", "BRIEF_ERROR positive round required\n"), result);
        Assert.Empty(Directory.GetFiles(Briefs, "review-q-*.md"));
    }

    [Fact]
    public void AlignsACleanDescendantAndAppendsTheLocalOnlyBlockToTwoSeats()
    {
        string ahead = Commit("ahead");
        var result = Run(pullHead);
        Assert.Equal((0, ""), (result.Code, result.Error));
        Assert.Contains($"RESET {tree} {ahead} -> {pullHead}", result.Output);
        Assert.Equal(pullHead, Git(tree, "rev-parse", "HEAD"));
        foreach (string role in new[] { "architecture", "quality", "tests" })
        {
            string text = File.ReadAllText(Path.Combine(Briefs, $"review-q-{role}.md"));
            Assert.Equal(role != "quality", text.Contains("Local seat Ω", StringComparison.Ordinal));
            Assert.Contains("current review", text);
        }
    }

    [Theory]
    [InlineData("dirty", 4, "HEAD_MISMATCH")]
    [InlineData("lag", 6, "PR_HEAD_LAG")]
    [InlineData("behind", 4, "HEAD_MISMATCH")]
    public void DeclinesMisalignedTreesWithoutWritingBriefs(string kind, int code, string message)
    {
        string worktreeHead;
        if (kind == "behind")
        {
            Git(tree, "reset", "--quiet", "--keep", baseline);
            worktreeHead = baseline;
        }
        else
        {
            worktreeHead = Commit("ahead");
            if (kind == "dirty") File.WriteAllText(Path.Combine(tree, "untracked.txt"), "retain");
            if (kind == "lag") Git(tree, "push", "--quiet", "origin", "HEAD:refs/heads/review");
        }
        var result = Run(pullHead);
        Assert.Equal(code, result.Code);
        Assert.Contains(message, result.Output);
        Assert.Equal(worktreeHead, Git(tree, "rev-parse", "HEAD"));
        Assert.Empty(Directory.GetFiles(Briefs, "review-q-*.md"));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
