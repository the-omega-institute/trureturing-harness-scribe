using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class CodexReviewRound
{
    private const string ImportHeading = "## Import rule (binding, every lane)";
    private const string ImportBlock = "mirror-import-rule-block";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        string? scratch = Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(scratch)) return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        scratch = Path.GetFullPath(scratch, directory);
        if (!Directory.Exists(scratch)) return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + scratch);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !ValidName(prefix)) return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);
        if (args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        if (args is not [var lane, _, _, _, _, _, var round])
            return Reject(error, 10, "BRIEF_ERROR --codex3|--pipeline LANE PR BRANCH WORKTREE ENVELOPE TARGET ROUND|NYXID_SEAT");
        if (!ValidName(lane)) return Reject(error, 13, "BRIEF_ERROR invalid name: " + lane);
        if (round.Length == 0 || !round.EnumerateRunes().All(r => Rune.GetUnicodeCategory(r) == UnicodeCategory.DecimalDigitNumber) ||
            !round.EnumerateRunes().Any(r => Rune.GetNumericValue(r) > 0))
            return Reject(error, 13, "BRIEF_ERROR positive round required");
        string owner = Environment.GetEnvironmentVariable("SCRIBE_REVIEW_REPOSITORY") ?? directory;
        string briefs = Path.Combine(scratch, "briefs");
        try
        {
            foreach (string seat in new[] { "quality", "architecture" })
            {
                string[] preparation = [.. args[..^1], seat];
                int result = StagedPreparation.RunSelected(owner, output, error, "review-preparation", "review-preparation", "prepare-review-round",
                    preparation, ReviewPreparation.Run, directory);
                if (result != 0) return result;
                string[] roles = seat == "quality" ? ["architecture", "tests"] : ["quality"];
                foreach (string role in roles)
                {
                    string name = $"review-{lane}-{role}";
                    string text = LaneBrief.Read(Path.Combine(briefs, name + ".md"));
                    if (!text.Contains(ImportHeading, StringComparison.Ordinal))
                    {
                        string local = Path.Combine(briefs, ImportBlock + ".md");
                        text += File.Exists(local) ? LaneBrief.Read(local) : LaneBrief.Template(ImportBlock, "StagedPreparation");
                    }
                    File.WriteAllText(Path.Combine(briefs, $"{name}-r{round}.md"), text);
                }
            }
            return 0;
        }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static bool ValidName(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z");

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
