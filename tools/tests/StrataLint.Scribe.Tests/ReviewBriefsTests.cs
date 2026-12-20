using System.Diagnostics;
using System.Text;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ReviewBriefsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("review-briefs-").FullName;
    private readonly string checkout;
    private readonly string head;

    public ReviewBriefsTests()
    {
        checkout = Directory.CreateDirectory(Path.Combine(root, "work tree")).FullName;
        Git("init", "--quiet");
        Git("remote", "add", "origin", "git@github.com:example/case.git");
        Git("-c", "user.name=Test", "-c", "user.email=tests@example.com", "commit", "--quiet", "--allow-empty", "-m", "base");
        Git("update-ref", "refs/remotes/origin/dev", "HEAD");
        File.WriteAllText(Path.Combine(checkout, "New.md"), "change\n");
        Git("add", "New.md");
        Git("-c", "user.name=Test", "-c", "user.email=tests@example.com", "commit", "--quiet", "-m", "add file");
        head = Git("rev-parse", "HEAD");
        Directory.CreateDirectory(Path.Combine(root, "scratch"));
        string bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        string gh = Path.Combine(bin, "gh");
        File.WriteAllText(gh, "#!/bin/sh\n[ \"$*\" = 'pr view 17 -R example/case --json title --jq .title' ] || exit 4\nprintf '%s\\n' 'Titre λ __HEAD__'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(root, "target.md"), "  Target __ROLE__\r\n🦋  \n");
    }

    private string Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = checkout, RedirectStandardOutput = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        string text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return text.Trim();
    }

    private (int Exit, string Output, string Error) Run(string seat, string target = "target.md")
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_REVIEW_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (installed is null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] { "review-briefs", "q", "17", "feature/branch", "work tree", "envelope path", target, seat })
            info.ArgumentList.Add(arg);
        info.Environment["SCRIBE_REVIEW_REPOSITORY"] = checkout;
        info.Environment["OP_SCRATCH"] = "scratch";
        info.Environment.Remove("OP_NAME_PREFIX");
        info.Environment["PATH"] = Path.Combine(root, "bin") + Path.PathSeparator + info.Environment["PATH"];
        using var child = Process.Start(info)!;
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(), stderr = child.StandardError.ReadToEndAsync();
        child.WaitForExit();
        return (child.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    [Theory]
    [InlineData("architecture")]
    [InlineData("quality")]
    public void RendersLiteralInputsAndTheSelectedRemoteSeat(string remote)
    {
        var result = Run(remote);
        Assert.Equal((0, ""), (result.Exit, result.Error));
        var expected = new StringBuilder();
        foreach (string role in new[] { "architecture", "quality", "tests" })
        {
            string name = $"review-q-{role}.md";
            byte[] bytes = File.ReadAllBytes(Path.Combine(root, "scratch", "briefs", name));
            string body = Encoding.UTF8.GetString(bytes);
            Assert.Contains("Titre λ __HEAD__", body);
            Assert.Contains("Target __ROLE__\n🦋", body);
            Assert.Contains("A\tNew.md", body);
            Assert.Contains("envelope path", body);
            Assert.Contains(head, body);
            Assert.Equal(role == remote, body.Contains("keep the reply under 12,000 characters", StringComparison.Ordinal));
            Assert.Equal(role == remote, body.Contains($"/{head}/<path>", StringComparison.Ordinal));
            Assert.Equal(role != remote, body.Contains("work tree", StringComparison.Ordinal));
            expected.AppendLine($"wrote {name} {bytes.Length} bytes");
        }
        Assert.Equal(expected.ToString(), result.Output);
    }

    [Theory]
    [InlineData("tests", "target.md", "NYXID_SEAT")]
    [InlineData("quality", "absent.md", "missing required input")]
    public void ReportsInputErrorsBeforeCreatingBriefs(string seat, string input, string diagnostic)
    {
        var result = Run(seat, input);
        Assert.Equal((13, ""), (result.Exit, result.Output));
        Assert.Contains(diagnostic, result.Error);
        Assert.False(Directory.Exists(Path.Combine(root, "scratch", "briefs")));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
