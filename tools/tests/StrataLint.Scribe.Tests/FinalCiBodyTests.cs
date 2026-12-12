using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class FinalCiBodyTests
{
    private static (int Code, string Output, string Error) Render(string body)
    {
        string? executable = Environment.GetEnvironmentVariable("SCRIBE_CI_BODY_TEST_COMMAND");
        var command = new ProcessStartInfo(executable ?? "dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (executable == null) command.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        command.ArgumentList.Add("final-ci-body");
        using var child = Process.Start(command)!;
        child.StandardInput.Write(JsonSerializer.Serialize(new { body, repository = "org/project", pr = "72", head = "abc", run = 23, required = 112, current = 51, steps = 2, blocks = 3 }));
        child.StandardInput.Close();
        var error = child.StandardError.ReadToEndAsync();
        string output = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        return (child.ExitCode, output, error.GetAwaiter().GetResult());
    }

    [Fact]
    public void ReplacesFourVerificationFormsAndAddsAttributionOnce()
    {
        const string surrounding = "Ω😀\n| unrelated | Required CI |\n";
        string original = surrounding + "| Required CI | was |\n| CI current reading extra | was |\nworkflow run [5] `required` pending\nCI run `5`\nVerification attribution: unit  \n";
        var result = Render(original);
        Assert.True(result.Code == 0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal(4, document.RootElement.GetProperty("lines").GetInt32());
        string changed = document.RootElement.GetProperty("body").GetString()!;
        Assert.Equal(surrounding + "| Required CI | `gh pr checks 72 --required` | `abc` | exit 0; required SUCCESS (job 112); current SUCCESS (job 51); run [23](https://github.com/org/project/actions/runs/23) |\n" +
            "| CI current reading | `gh run view 23 --json jobs` | `abc` | exit 0; current SUCCESS, job 51; 2 rules steps with 3 Block diagnostics |\n" +
            "At delivered head `abc`, workflow run [23](https://github.com/org/project/actions/runs/23) reports `required`: success (job 112); `current`: success (job 51); its 2 rules steps report 3 Block diagnostics.\n" +
            "CI run `23` at `abc`: `current` SUCCESS (job 51) and `required` SUCCESS (job 112); the 2 rules steps report 3 Block diagnostics.\n" +
            "Verification attribution: unit The Claude Code orchestrator read the final CI readings at the delivered head from the run and its raw job log.\n", changed);
        var repeat = Render(changed);
        using var again = JsonDocument.Parse(repeat.Output);
        Assert.Equal(changed, again.RootElement.GetProperty("body").GetString());
        Assert.Equal(3, again.RootElement.GetProperty("lines").GetInt32());
    }

    [Fact]
    public void AttributionAloneCannotAuthorizeAnEdit()
    {
        var result = Render("Verification attribution: reviewer\n| Required CI |\n");
        Assert.Equal(1, result.Code);
        Assert.Equal("CI_BODY_FAIL no-pending-lines\n", result.Output);
        Assert.Empty(result.Error);
    }
}
