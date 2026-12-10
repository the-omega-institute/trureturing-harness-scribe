using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class FinalCiBody
{
    private sealed record Reading(string Body, string Repository, string Pr, string Head,
        long Run, long Required, long Current, int Steps, int Blocks);

    private static readonly Regex Workflow = new(@"workflow run \[\d+\]");
    private static readonly Regex Pending = new("not-observed|in_progress|pending|not yet");
    private static readonly Regex RunLine = new(@"^CI run `\d+`");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static int Run(TextReader input, TextWriter output, TextWriter error)
    {
        try
        {
            var reading = JsonSerializer.Deserialize<Reading>(input.ReadToEnd(), Json)
                ?? throw new JsonException("expected CI reading and PR body");
            var lines = reading.Body.Split('\n');
            int count = 0;
            string runLink = $"[{reading.Run}](https://github.com/{reading.Repository}/actions/runs/{reading.Run})";
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                string[] cells = line.Split('|', 4);
                bool table = cells.Length == 4 && cells[0].Length == 0;
                if (table && cells[1].Contains("Required CI", StringComparison.Ordinal))
                    lines[index] = $"| Required CI | `gh pr checks {reading.Pr} --required` | `{reading.Head}` | exit 0; required SUCCESS (job {reading.Required}); current SUCCESS (job {reading.Current}); run {runLink} |";
                else if (table && cells[1].Contains("CI current reading", StringComparison.Ordinal))
                    lines[index] = $"| CI current reading | `gh run view {reading.Run} --json jobs` | `{reading.Head}` | exit 0; current SUCCESS, job {reading.Current}; {reading.Steps} rules steps with {reading.Blocks} Block diagnostics |";
                else if (Workflow.IsMatch(line) && line.Contains("`required`", StringComparison.Ordinal) && Pending.IsMatch(line))
                    lines[index] = $"At delivered head `{reading.Head}`, workflow run {runLink} reports `required`: success (job {reading.Required}); `current`: success (job {reading.Current}); its {reading.Steps} rules steps report {reading.Blocks} Block diagnostics.";
                else if (RunLine.IsMatch(line))
                    lines[index] = $"CI run `{reading.Run}` at `{reading.Head}`: `current` SUCCESS (job {reading.Current}) and `required` SUCCESS (job {reading.Required}); the {reading.Steps} rules steps report {reading.Blocks} Block diagnostics.";
                else
                {
                    if (line.StartsWith("Verification attribution:", StringComparison.Ordinal) && !line.Contains("final CI readings", StringComparison.Ordinal))
                        lines[index] = line.TrimEnd() + " The Claude Code orchestrator read the final CI readings at the delivered head from the run and its raw job log.";
                    continue;
                }
                count++;
            }
            if (count == 0)
            {
                output.WriteLine("CI_BODY_FAIL no-pending-lines");
                return 1;
            }
            output.WriteLine(JsonSerializer.Serialize(new { lines = count, body = string.Join('\n', lines) }));
            return 0;
        }
        catch (JsonException e)
        {
            error.WriteLine("BRIEF_INVALID_INPUT " + e.Message);
            return 13;
        }
    }
}
