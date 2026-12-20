using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class StandingBodyTests
{
    private const string Head = "2222222222222222222222222222222222222222";
    private const string Header = "| round | head | seat | carrier | decision |\n|---|---|---|---|---|";
    private const string Layout = "Round 1 seat layout at `prior`: assigned seats";
    private static readonly string[] Rows = ["| 1 | `a` | architecture | codex-cli | approve |"];

    private static (int Code, string Output, string Error) Render(string body, string tally = "Round 1 tally: 1 approve",
        string next = "Round 2 seat layout at `HEAD`", string[]? rows = null)
    {
        var json = JsonSerializer.Serialize(new { body, head = Head, spec = new { rows = rows ?? Rows, tally, next } });
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_STANDING_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("standing-body");
        using var process = Process.Start(info)!;
        process.StandardInput.Write(json);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    [Fact]
    public void RemovesPendingTallyAndOnlyReplacesTheLastLayout()
    {
        string text = Header + "\n\n" + Layout + "\nRound 1 tally: 0 approve, 0 reject, 0 abstain draft\n\n" + Layout + "\nFin 😀";
        var actual = Render(text);
        Assert.True(actual.Code == 0, actual.Error);
        string expected = Header + "\n" + Rows[0] + "\n\n" + Layout + "\nRound 1 tally: 1 approve\n\nRound 2 seat layout at `" + Head + "`\nFin 😀";
        Assert.Equal(expected, actual.Output);
    }

    [Fact]
    public void InsertsAfterLastStandingRowEvenWithAnUppercaseHeader()
    {
        string existing = "| 1 | old | tests | codex-cli | approve |";
        var result = Render(Header.Replace("round", "Round", StringComparison.Ordinal) + "\n" + existing + "\n\n" + Layout);
        Assert.Equal(0, result.Code);
        Assert.Contains(existing + "\n" + Rows[0], result.Output, StringComparison.Ordinal);
        var refused = Render(Header.Replace("round", "Round", StringComparison.Ordinal) + "\n" + Layout);
        Assert.Equal(13, refused.Code);
        Assert.Equal("BRIEF_INVALID_INPUT ValueError: no standing table\n", refused.Error);
    }

    [Fact]
    public void RejectsNarrationBeforeStaleStatusAndTableLookup()
    {
        var result = Render("Round 1 is pending.", next: "the reviewers said nothing");
        Assert.Equal(13, result.Code);
        Assert.Equal("BRIEF_INVALID_INPUT ValueError: PROCESS_NARRATION 'said' in: the reviewers said nothing\n", result.Error);
        Assert.Empty(result.Output);
        Assert.Contains("ADJUDICATION_NARRATION 'seats'", Render("", tally: "Disagreement adjudication: seats disagree").Error, StringComparison.Ordinal);
        Assert.Contains("STALE_STATUS", Render("Round 1 is pending.").Error, StringComparison.Ordinal);
        Assert.Contains("no layout line", Render(Header).Error, StringComparison.Ordinal);
    }
}
