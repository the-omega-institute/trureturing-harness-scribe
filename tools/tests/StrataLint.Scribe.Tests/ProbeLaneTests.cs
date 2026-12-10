using System.Diagnostics;
using System.Text;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ProbeLaneTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("probe-into-lane-").FullName;
    private const string Flight = "2fc726b0f1fe784f694fd23d";
    private const string Module = "D5/S3/Quantum/Foundation/FuchsLogarithmBasisRefutation";
    private string Lanes => Path.Combine(root, "lanes");

    public ProbeLaneTests()
    {
        Git("init", "-q");
        Git("remote", "add", "origin", "git@github.com:the-omega-institute/trureturing.git");
        string gh = Path.Combine(root, "gh");
        File.WriteAllText(gh, """
            #!/bin/sh
            [ "$*" = 'issue view 18588 -R the-omega-institute/trureturing --json title -q .title' ] || exit 6
            printf '%s\n' 'Open problem: Fuchs 😀 @module@'
            """ + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    [Fact]
    public void ProducesBothFilesFromLatestNumericAttemptWithLiteralValues()
    {
        WriteAttempt("2", "{}");
        WriteAttempt("10", """{"conclusion":{"module_plan":{"α":"@issue@","list":[{"x":1.0},[]]},"triage":[],"scratch_files":[{"path":"a😀","role":"proof"}]}}""");
        var run = Run();
        Assert.True(run.Code == 0, run.Error);
        string target = File.ReadAllText(Path.Combine(Lanes, "fuchs.target.md"));
        using var spec = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Lanes, "fuchs.json")));
        Assert.Equal(target, spec.RootElement.GetProperty("target_md").GetString());
        Assert.Equal("Fuchs 😀 @module@ (refuted)", spec.RootElement.GetProperty("title").GetString());
        Assert.Contains("attempt-10", target, StringComparison.Ordinal);
        Assert.Contains("  - `a😀`: proof", target, StringComparison.Ordinal);
        Assert.Contains("   \"x\": 1.0", target, StringComparison.Ordinal);
        Assert.Equal("LANE fuchs " + target.EnumerateRunes().Count() + "\n", run.Output);
    }

    [Fact]
    public void RefusesMissingAndMalformedEvidenceBeforeReplacingAnExistingTarget()
    {
        Directory.CreateDirectory(Lanes);
        File.WriteAllText(Path.Combine(Lanes, "fuchs.target.md"), "previous");
        Assert.Equal(11, Run().Code);
        WriteAttempt("1", """{"conclusion":{"module_plan":[1],"triage":[],"scratch_files":[{"path":4}]}}""");
        Assert.Equal(13, Run().Code);
        Assert.Equal(13, Run("other").Code);
        Assert.Equal("previous", File.ReadAllText(Path.Combine(Lanes, "fuchs.target.md")));
        Assert.False(File.Exists(Path.Combine(Lanes, "fuchs.json")));
    }

    [Fact]
    public void RecoversFromASecondReplacementFailureWithTheFirstFileIntact()
    {
        WriteAttempt("1", """{"conclusion":{"module_plan":["module"],"triage":{}}}""");
        string target = Path.Combine(Lanes, "fuchs.target.md");
        Directory.CreateDirectory(target);
        Assert.Equal(16, Run().Code);
        Assert.True(File.Exists(Path.Combine(Lanes, "fuchs.json")));
        Assert.True(File.Exists(target + ".tmp"));
        Directory.Delete(target);
        Assert.Equal(0, Run().Code);
        Assert.False(File.Exists(target + ".tmp"));
    }

    private void WriteAttempt(string attempt, string json)
    {
        string dir = Path.Combine(root, Flight, "attempt-" + attempt);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "result.json"), json);
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string a in args) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private (int Code, string Output, string Error) Run(string settlement = "Refuted")
    {
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_PROBE_LANE_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment["SCRIBE_REVIEW_REPOSITORY"] = root;
        info.Environment["OP_SCRATCH"] = root;
        info.Environment["SSHX_HOME"] = root;
        info.Environment["PATH"] = root + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string a in new[] { "lane-from-probe", "fuchs", "18588", settlement, Module, ".", Flight, "fuchs-1996", "Refute Fuchs" })
            info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
