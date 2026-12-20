using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class SearchExclusionsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("research-exclusions-").FullName;
    private string Source => Path.Combine(root, "briefs", "search-exclusions.md");
    private string Result => Path.Combine(root, "briefs", "search-exclusions-compact.md");

    public SearchExclusionsTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "briefs"));
        Directory.CreateDirectory(Path.Combine(root, "D5"));
        File.WriteAllText(Path.Combine(root, "D5", "citation.md"), "2401.10001\n2409.0032\n2501.10001\n");
        Git("init", "-q");
        Git("remote", "add", "origin", "git@github.com:owner/project.git");
        Git("add", "D5");
        Git("-c", "user.name=Test", "-c", "user.email=test@example.org", "commit", "-qm", "citations");
        Git("update-ref", "refs/remotes/origin/dev", "HEAD");
    }

    [Fact]
    public void CompactsOrderedNamesAndIdentifiersFromBothSources()
    {
        File.WriteAllText(Source, "A heading\r\n- Named 😀 problem — extra\r\nNamed 😀 problem: second\n" +
            "Sources quant-ph/9601020 2401.10001 A000012 A000012\nInvalid .2405.00012 and 2405.000000\n");
        var run = Run("2401-2409");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal("EXCL_COMPACT ids 3 repo_ids_window 2 oeis 1 named 2\n", run.Output);
        Assert.Equal("Exclude (already preregistered, settled, triaged or held in this repository; do not propose again). " +
            "Also check the repository's public open-problems page. arXiv identifiers: 2401.10001, 2409.0032, quant-ph/9601020.\n\n" +
            "OEIS sequences: A000012.\n\nItems without an arXiv identifier: Named 😀 problem.\n", File.ReadAllText(Result));
    }

    [Fact]
    public void MatchesOriginalUnicodeDigitsAndWordBoundaries()
    {
        File.WriteAllText(Source, "Prior 𝟚𝟜𝟘𝟙.𝟘𝟘𝟘𝟘𝟙 A𝟘𝟘𝟘𝟘𝟘𝟙\nx\u0301A000013 A000014\u0301 math/1234567\u0301.");
        var run = Run();
        Assert.Equal("EXCL_COMPACT ids 2 repo_ids_window 0 oeis 3 named 0\n", run.Output);
        Assert.Contains("math/1234567, 𝟚𝟜𝟘𝟙.𝟘𝟘𝟘𝟘𝟙", File.ReadAllText(Result), StringComparison.Ordinal);
        Assert.Contains("A000013, A000014, A𝟘𝟘𝟘𝟘𝟘𝟙", File.ReadAllText(Result), StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesEarlierOutputOnFailureAndRecovers()
    {
        File.WriteAllText(Result, "earlier");
        Assert.Equal(11, Run("bad").Code);
        File.WriteAllText(Source, "");
        Assert.Equal(13, Run("bad").Code);
        Assert.Equal(10, Run("a", "b", "c").Code);
        Assert.Equal("earlier", File.ReadAllText(Result));
        Assert.Equal(0, Run("2409-2401", "ignored").Code);
        Assert.DoesNotContain("2401.10001", File.ReadAllText(Result), StringComparison.Ordinal);
    }

    [Fact]
    public void QueriesBothTitleFormsByNumberAndRetainsOutputOnSecondQueryFailure()
    {
        File.WriteAllText(Source, "");
        string gh = Path.Combine(root, "gh");
        File.WriteAllText(gh, """
            #!/bin/sh
            [ "$1 $2 $3 $4 $5 $6 $7" = "issue list -R owner/project --state open --search" ] || exit 2
            case "$8" in
                'Preregister in:title') echo '[{"number":1,"title":"Preregister 2410.01234"}]';;
                'preregistration in:title')
                    [ -f fail-second ] && exit 3
                    echo '[{"number":1,"title":"Ignored differing title"},{"number":2,"title":"Open problem (quant-ph/9601020)"}]';;
                *) exit 4;;
            esac
            """ + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var run = Run("--preregistrations");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal("EXCL_COMPACT ids 2 repo_ids_window 0 oeis 0 named 0\n", run.Output);
        string accepted = File.ReadAllText(Result);
        Assert.Contains("2410.01234, quant-ph/9601020", accepted, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "fail-second"), "");
        Assert.Equal(16, Run("--preregistrations", "bad").Code);
        Assert.Equal(accepted, File.ReadAllText(Result));
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private (int Code, string Output, string Error) Run(params string[] args)
    {
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_EXCLUSIONS_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment["SCRIBE_REVIEW_REPOSITORY"] = root;
        info.Environment["OP_SCRATCH"] = root;
        info.Environment["PATH"] = root + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("compact-search-exclusions");
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
