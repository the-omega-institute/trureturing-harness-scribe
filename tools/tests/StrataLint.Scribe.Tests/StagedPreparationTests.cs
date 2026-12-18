using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class StagedPreparationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("staged-prep-").FullName;
    private bool repositoryInitialized;
    private string Scratch => Path.Combine(root, "scratch");
    private string Briefs => Path.Combine(Scratch, "briefs");

    public StagedPreparationTests()
    {
        Directory.CreateDirectory(Briefs);
        string lanes = Directory.CreateDirectory(Path.Combine(Scratch, "lanes")).FullName;
        File.WriteAllText(Path.Combine(lanes, "sample.json"), JsonSerializer.Serialize(new
        {
            lane = "sample", title = "Dossier Ω", worktree = "/visible/worktree", branch = "lane/sample",
            module = "D5/Sample", gid = "D5/Sample.result", target_md = "A theorem about λ.", commit_subject = "Settle sample"
        }));
        File.WriteAllText(Path.Combine(Briefs, "goal-artifact.yaml"), "GoalArtifact:\n  sample: λ\n");
        File.WriteAllBytes(Path.Combine(Briefs, "mirror-reuse-block.md"), "CUSTOM\r\n"u8.ToArray());
    }

    private (int Exit, string Output, string Error) Run(params string[] args)
    {
        if (!repositoryInitialized)
        {
            using var init = Process.Start(new ProcessStartInfo("git", "init --quiet") { WorkingDirectory = root })!;
            init.WaitForExit();
            Assert.Equal(0, init.ExitCode);
            repositoryInitialized = true;
        }
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_STAGED_PREP_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (installed is null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("prepare-stage-briefs");
        foreach (string arg in args) info.ArgumentList.Add(arg);
        foreach (string key in new[] { "OP_PROVENANCE_MD", "OP_NAME_PREFIX", "OP_LOCK_ROUNDS", "OP_POLL_SECONDS" })
            info.Environment.Remove(key);
        info.Environment["OP_SCRATCH"] = Scratch;
        using var child = Process.Start(info)!;
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(), stderr = child.StandardError.ReadToEndAsync();
        child.WaitForExit();
        return (child.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    [Fact]
    public void CompletePreparationMatchesAllFourHistoricalFilesAndPreservesFinalOverrideBytes()
    {
        var result = Run("sample", "architecture");
        Assert.Equal("", result.Error);
        Assert.Equal(0, result.Exit);
        Assert.Contains("stageB patched\n", result.Output);
        Assert.Contains("mirror-check-sample.md unchanged moving_ref_left 0\n", result.Output);
        const string headingPrefix = "# sshx implementation-seat brief — lane `op-sample` — Dossier Ω";
        const string historicalHeading = headingPrefix + " (probe-verified; same-PR deposit; open the PR, no auto-merge)\n";
        const string stageAHeading = headingPrefix +
            " (STAGE A: module + mirror only — no doors; a mirror-check seat and a Stage-B doors seat follow)\n";
        const string stageBHeading = headingPrefix +
            " (STAGE B: doors only — the module, mirror and emitted md are ALREADY in the worktree, uncommitted, and passed a read-only mirror check; run the doors, one builder commit, late dedupe, push, PR)\n";
        var expected = new (string File, string Digest, string? StageHeading)[]
        {
            ("impl-op-w1-sample.md", "e12c87c2cde6b212ac7afc7e7f2a2cd74604354cf7407b807b33a1b840e88389", null),
            ("impl-op-w1-sample.stageA.md", "c4d73223bbb37d82f98cc7d68066bf1fa42cb46f6ad6a52a4def7816026378e1", stageAHeading),
            ("impl-op-w1-sample.stageB.md", "b0d7e3d66d3de45a748c80eff25e4f3c1cd2aeead54f29408888ea6bf42f8aa4", stageBHeading),
            ("mirror-check-sample.md", "d059a5695aa87becdc890047c92d3e76b7d233d3e834d30ce034ec6ad5d3d3d9", null),
        };
        // Darwin's temporary directories may be reached via a symbolic /var or /tmp.
        string scratch = result.Output.Split("/briefs/impl-op-w1-sample.md ", 2, StringSplitOptions.None)[0];
        var utf8 = new UTF8Encoding(false, true);
        foreach (var (file, digest, stageHeading) in expected)
        {
            string text = utf8.GetString(File.ReadAllBytes(Path.Combine(Briefs, file)));
            if (stageHeading is not null)
            {
                Assert.StartsWith(stageHeading, text, StringComparison.Ordinal);
                text = historicalHeading + text[stageHeading.Length..];
            }
            string portable = text.Replace(scratch, "<SCRATCH>", StringComparison.Ordinal);
            Assert.Equal(digest, Convert.ToHexStringLower(SHA256.HashData(utf8.GetBytes(portable))));
        }
        Assert.EndsWith("CUSTOM\r\n", File.ReadAllText(Path.Combine(Briefs, "mirror-check-sample.md")));
        Assert.Equal(result, Run("sample", "architecture"));
    }

    [Fact]
    public void RejectedReviewSeatRetainsOnlyTheCompletedLaneBrief()
    {
        var result = Run("sample", "tests");
        Assert.Equal(13, result.Exit);
        Assert.StartsWith("BRIEF_ERROR NYXID_SEAT", result.Error);
        Assert.True(File.Exists(Path.Combine(Briefs,"impl-op-w1-sample.md")));
        Assert.False(File.Exists(Path.Combine(Briefs,"impl-op-w1-sample.stageB.md")));
    }

    [Theory]
    [InlineData("conventional", 0)]
    [InlineData("registered", 0)]
    [InlineData("unregistered", 11)]
    [InlineData("prunable", 11)]
    [InlineData("bare caller", 11)]
    public void CheckoutSelectionUsesTheMainCloneOrTheRegisteredCaller(string layout, int expected)
    {
        string primary = Directory.CreateDirectory(Path.Combine(root, "primary")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(root, "other checkout")).FullName;
        string caller = Directory.CreateDirectory(Path.Combine(root, "caller Ω")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(caller, "nested")).FullName;
        string directory = layout == "bare caller" ? primary : nested;
        bool conventional = layout == "conventional";
        string primaryRecord = $"worktree {primary}\0" + (conventional ? "HEAD 1234\0branch refs/heads/dev\0" : "bare\0");
        string listing = primaryRecord + "\0" + $"worktree {other}\0HEAD 2345\0detached\0\0";
        if (layout is "conventional" or "registered" or "prunable")
        {
            string metadata = layout == "prunable" ? "prunable gitdir file points to non-existent location" : "locked Shared checkout";
            listing += $"worktree {caller}\0HEAD 3456\0branch refs/heads/lane\0{metadata}\0\0";
        }

        (int, string, string) Git(ProcessStartInfo command)
        {
            Assert.Equal("git", command.FileName);
            return command.ArgumentList.ToArray() switch
            {
                ["worktree", "list", "--porcelain", ..] when command.WorkingDirectory == directory =>
                    (0, command.ArgumentList.Contains("-z") ? listing : listing.Replace('\0', '\n'), ""),
                ["rev-parse", "--is-bare-repository"] when command.WorkingDirectory == primary =>
                    (0, conventional ? "false\n" : "true\n", ""),
                ["rev-parse", "--is-inside-work-tree", "--show-toplevel"] when command.WorkingDirectory == directory =>
                    layout == "bare caller" ? (128, "false\n", "fatal: this operation must be run in a work tree\n") :
                        (0, "true\n" + StagedPreparation.PhysicalPath(caller) + "\n", ""),
                _ => throw new InvalidOperationException("Unexpected Git command: " + string.Join(' ', command.ArgumentList))
            };
        }

        using var error = new StringWriter();
        int result = StagedPreparation.CheckCheckout(directory, error, out string selected, Git);

        Assert.Equal(expected, result);
        if (expected == 0)
        {
            Assert.Equal(conventional ? primary : StagedPreparation.PhysicalPath(caller), selected);
            Assert.Equal("", error.ToString());
        }
        else
        {
            Assert.Equal("", selected);
            Assert.Contains("PIPELINE_MAIN_CHECKOUT", error.ToString());
        }
    }

    [Fact]
    public void SelectedToolRestoresTheWorkingDirectoryAndPassesLiteralArguments()
    {
        string scope = Directory.CreateDirectory(Path.Combine(root, "Meta", "review-briefs")).FullName;
        File.WriteAllText(Path.Combine(scope, "mise.toml"), "");
        string cwd = Directory.CreateDirectory(Path.Combine(root, "external ' scratch")).FullName;
        string[] args = ["--flag", "", "two words", "quote'\" $(literal)\nΩ"];
        using var output = new StringWriter();
        using var error = new StringWriter();

        int result = StagedPreparation.RunSelected(root, output, error, "review-briefs", "review-briefs",
            "review-briefs", args, (_, _, _, _) => throw new InvalidOperationException("Expected a selected tool"),
            cwd, new Dictionary<string, string> { ["OP_SCRATCH"] = cwd }, execute: command =>
            {
                Assert.Equal("mise", command.FileName);
                Assert.Equal(cwd, command.WorkingDirectory);
                Assert.Equal(cwd, command.Environment["OP_SCRATCH"]);
                string[] expected = ["-C", scope, "exec", "http:trureturing-scribe-review-briefs", "--",
                    "/bin/sh", "-c", "cd \"$1\" && shift && exec \"$@\"", "sh", cwd,
                    "trureturing-scribe", "review-briefs", .. args];
                Assert.Equal(expected, command.ArgumentList);
                return (23, "nested output\n", "nested error\n");
            });

        Assert.Equal(23, result);
        Assert.Equal("nested output\n", output.ToString());
        Assert.Equal("nested error\n", error.ToString());
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
