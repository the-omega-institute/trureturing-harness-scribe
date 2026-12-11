using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class BriefDoorBaseTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("brief-door-").FullName;

    private (int Exit, string Output, string Error) Run(params string[] files)
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_BRIEF_DOOR_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (installed == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("fix-brief-door-base");
        foreach (string file in files) info.ArgumentList.Add(file);
        info.Environment["OP_SCRATCH"] = root;
        info.Environment.Remove("OP_NAME_PREFIX");
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Fact]
    public void UpdatesInOrderAndPreservesPreviouslyCompletedFilesOnFailure()
    {
        string first = Path.Combine(root, "Stage A.md");
        string last = Path.Combine(root, "mirror.md");
        const string gate = "make gate BASE=\"$(git rev-parse origin/dev^{commit})\"\n";
        File.WriteAllText(first, gate.Replace("\n", "\r\n", StringComparison.Ordinal));
        File.WriteAllText(last, gate);
        var result = Run("Stage A.md", "absent.md", "mirror.md");
        Assert.Equal(11, result.Exit);
        Assert.Equal("Stage A.md changed moving_ref_left 0\n", result.Output);
        Assert.StartsWith("BRIEF_INPUT_MISSING ", result.Error);
        Assert.Equal("d59b12050418815a227420040306700c4a4b948cf43ebc1c265f801b1fed678b",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(first))));
        Assert.Equal(gate, File.ReadAllText(last));
        Assert.Equal((0, "Stage A.md unchanged moving_ref_left 0\nmirror.md changed moving_ref_left 0\n", ""), Run("Stage A.md", "mirror.md"));
    }

    [Fact]
    public void PinsBothDepositFormsAndCountsUnresolvedUnicodeBoundaries()
    {
        string path = Path.Combine(root, "stage.md");
        const string prefix = "\n    git merge-base --is-ancestor origin/dev HEAD && make ";
        File.WriteAllText(path, prefix + "deposit GID=𝒢.X BASE=origin/dev\n" +
            prefix + "deposit-uncovered ATOM_ID=x GID=$1 BASE=origin/dev\n" +
            "BASE=origin/dev\u0301 BASE=origin/dev𝑥 BASE=origin/dev² BASE=origin/dev_ BASE=origin/dev.");
        Assert.Equal((0, "stage.md changed moving_ref_left 2\n", ""), Run("stage.md"));
        string updated = File.ReadAllText(path);
        Assert.Contains("&& make deposit GID=𝒢.X BASE=\"$B\"", updated);
        Assert.Contains("&& make deposit-uncovered ATOM_ID=x GID=$1 BASE=\"$B\"", updated);
        Assert.Equal(2, updated.Split("Freshness against the latest dev is the CI merge-tree check").Length);
        Assert.Equal((0, "stage.md unchanged moving_ref_left 2\n", ""), Run("stage.md"));
        Assert.Equal(updated, File.ReadAllText(path));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
