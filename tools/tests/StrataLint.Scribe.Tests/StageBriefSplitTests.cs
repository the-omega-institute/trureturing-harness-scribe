using System.Diagnostics;
using System.Security.Cryptography;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class StageBriefSplitTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("stage-split-").FullName;

    private (int Exit, string Output, string Error) Run(params string[] args)
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_STAGE_SPLIT_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root
        };
        if (installed == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("split-stage-brief");
        foreach (string arg in args) info.ArgumentList.Add(arg);
        info.Environment.Remove("OP_NAME_PREFIX");
        using var command = Process.Start(info)!;
        string output = command.StandardOutput.ReadToEnd(), error = command.StandardError.ReadToEnd();
        command.WaitForExit();
        return (command.ExitCode, output, error);
    }

    [Fact]
    public void PositionalSplitMatchesOriginalThreeOutputs()
    {
        string folder = Path.Combine(root, "scratch", "briefs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "impl-op-w1-a.md"), "# Probe (probe-verified; deposit; open the PR, no auto-merge)\n\n## Steps\n1. Run\n5. **Deposit** once\n7. `git push\n## Result envelope\nend\n");
        Assert.Equal((0, "stageA 4719 stageB 10609 mirror-check 8711\n", ""),
            Run("scratch", "a", "/visible/worktree", "lane/alpha", "D5/Sample"));
        var expected = new Dictionary<string, string>
        {
            ["impl-op-w1-a.stageA.md"] = "ec9d8e059ed351ce60a6256de83d7bab34fb96a9ebfdee1510747622c9c6a7b7",
            ["impl-op-w1-a.stageB.md"] = "3d1081cd2769ec90b2b6cb16a9a6fddd042be7576367e0a8600c21cea83aa8bf",
            ["mirror-check-a.md"] = "19c4bc2717819c056828ce711f78240b7b408cfc765a21fc4cc972b77bd931f9"
        };
        foreach (var (file, digest) in expected)
            Assert.Equal(digest, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, file)))));
    }

    [Fact]
    public void InvalidSeatOrStageAnchorDoesNotOverwriteExistingBriefs()
    {
        string folder = Path.Combine(root, "scratch", "briefs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "impl-op-w1-a.md"), "## Steps\nMissing deposit\n## Result envelope\n");
        string output = Path.Combine(folder, "impl-op-w1-a.stageA.md");
        File.WriteAllText(output, "previous\n");
        var invalidSeat = Run("scratch", "a", "tree", "branch", "module", "tests");
        Assert.Equal(13, invalidSeat.Exit);
        Assert.StartsWith("BRIEF_ERROR ", invalidSeat.Error);
        var missingAnchor = Run("scratch", "a", "tree", "branch", "module");
        Assert.Equal(13, missingAnchor.Exit);
        Assert.StartsWith("BRIEF_INVALID_INPUT ", missingAnchor.Error);
        Assert.Equal("previous\n", File.ReadAllText(output));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
