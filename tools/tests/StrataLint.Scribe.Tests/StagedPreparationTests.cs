using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class StagedPreparationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("staged-prep-").FullName;
    private string Scratch => Path.Combine(root, "scratch");
    private string Briefs => Path.Combine(Scratch, "briefs");

    public StagedPreparationTests()
    {
        using var init = Process.Start(new ProcessStartInfo("git", "init --quiet") { WorkingDirectory = root })!;
        init.WaitForExit();
        Assert.Equal(0, init.ExitCode);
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
        var expected = new Dictionary<string, string>
        {
            ["impl-op-w1-sample.md"] = "b03def3b44fa1588fe7052df79b4ef1a1fac3d3138698d964618699d94887404",
            ["impl-op-w1-sample.stageA.md"] = "8c89d91670b27692580e1d3ad08b6c138e34c20ae8a7019140fa0ad6574a4a17",
            ["impl-op-w1-sample.stageB.md"] = "455dd68a757b5032e18b503f111e1455d72048fe6d87d506d7fcb4f0fb40ef4d",
            ["mirror-check-sample.md"] = "0abb498b75b2f6a65cbfbdff38093ed6c4fce9bbc3a46a71356947ccac79950a",
        };
        foreach (var pair in expected)
        {
            string text = File.ReadAllText(Path.Combine(Briefs, pair.Key));
            // Darwin's temporary directories may be reached via a symbolic /var or /tmp.
            string scratch = result.Output.Split("/briefs/impl-op-w1-sample.md ", 2, StringSplitOptions.None)[0];
            string portable = text.Replace(scratch, "<SCRATCH>", StringComparison.Ordinal);
            Assert.Equal(pair.Value, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(portable))));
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

    public void Dispose() => Directory.Delete(root, recursive: true);
}
