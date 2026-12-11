using System.Diagnostics;
using System.Security.Cryptography;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class LaneBriefTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("scribe-lane-brief-").FullName;

    private (int Exit, string Output, string Error) Run(params string[] args)
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_LANE_BRIEF_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = root
        };
        if (installed == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("lane-brief");
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment["OP_PROVENANCE_MD"] = "Agent line ✓\n";
        info.Environment.Remove("OP_NAME_PREFIX");
        using var command = Process.Start(info)!;
        string output = command.StandardOutput.ReadToEnd();
        string error = command.StandardError.ReadToEnd();
        command.WaitForExit();
        return (command.ExitCode, output, error);
    }

    [Fact]
    public void IssuedImplementationBriefMatchesHistoricalBytesAndUnicodeLength()
    {
        string folder = Path.Combine(root, "scratch", "briefs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "goal-artifact.yaml"), "wrapper\n  goal: active\n    value: nested\n");
        File.WriteAllText(Path.Combine(root, "spec.json"), """
            {"lane":"demo","title":"A π proof 🤖","branch":"lane/math/sample","worktree":"/tmp/lane x",
             "module":"D5/Test/Term","gid":"D5/Test/Term.result","target_md":"Target π\n","commit_subject":"Deposit 🙂"}
            """);
        Assert.Equal((0, "scratch/briefs/impl-op-w1-demo.md 39413\n", ""), Run("./scratch///", "spec.json"));
        byte[] raw = File.ReadAllBytes(Path.Combine(folder, "impl-op-w1-demo.md"));
        Assert.Equal("f3859752e6d6254cc552b679fd2d172c8da7ac090263d1117958084e9290b462",
            Convert.ToHexStringLower(SHA256.HashData(raw)));
    }

    [Theory]
    [InlineData("{}", 13, "BRIEF_ERROR")]
    [InlineData("[1]", 13, "BRIEF_INVALID_INPUT")]
    [InlineData("{", 13, "BRIEF_INVALID_INPUT")]
    public void InvalidSpecLeavesExistingBriefIntact(string spec, int expected, string diagnostic)
    {
        string folder = Path.Combine(root, "scratch", "briefs");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "impl-op-w1-demo.md");
        File.WriteAllText(file, "original\n");
        File.WriteAllText(Path.Combine(root, "spec.json"), spec);
        var result = Run("scratch", "spec.json");
        Assert.Equal(expected, result.Exit);
        Assert.Empty(result.Output);
        Assert.StartsWith(diagnostic + " ", result.Error);
        Assert.Equal("original\n", File.ReadAllText(file));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
