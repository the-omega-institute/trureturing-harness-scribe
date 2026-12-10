using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class ReviewRevisions
{
    private const string Carrier = "**Carrier composition.** `CLAUDE.md` §5.11 assigns every verification task to codex-cli: review rounds (architecture, quality and tests seats), mirror checks, judgement-form checks and completion audits. nyxid-oracle takes reasoning tasks only. A review round uses three codex-cli verification seats. §5.2 and §5.8 then require the record to state that the round was judged by a single model family and makes no model-diversity claim; a record that states this is compliant. Treat as a finding only a record that claims model diversity for such a round, or that names a carrier the round did not use.";
    private static readonly Regex PreviousCarrier = new(@"\*\*Carrier composition and its fallback\.\*\*.*?with no fallback evidence\.", RegexOptions.Singleline);
    private const string EmptyRevisions = "\nrevisions: []\n";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error, string? scratch = null)
    {
        if (args.Length == 0 || args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        scratch ??= Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(scratch)) return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        string root = Path.GetFullPath(scratch, directory);
        if (!Directory.Exists(root)) return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + root);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !Regex.IsMatch(prefix, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);
        try
        {
            string goal = LaneBrief.Read(Path.Combine(root, "briefs", "goal-artifact.yaml"));
            int start = goal.IndexOf("  revisions:", StringComparison.Ordinal);
            if (start < 0) return Reject(error, 13, "BRIEF_INVALID_INPUT ValueError: substring not found");
            string revisions = string.Join('\n', goal[start..].TrimEnd('\n').Split('\n')
                .Select(line => line.StartsWith("  ", StringComparison.Ordinal) ? line[2..] : line));
            foreach (string file in args)
            {
                string path = Path.GetFullPath(file, directory);
                string original = LaneBrief.Read(path);
                string updated = PreviousCarrier.Replace(original, Carrier);
                int index = updated.IndexOf(EmptyRevisions, StringComparison.Ordinal);
                if (index >= 0)
                    updated = string.Concat(updated.AsSpan(0, index), "\n" + revisions + "\n", updated.AsSpan(index + EmptyRevisions.Length));
                File.WriteAllText(path, updated);
                string state = updated == original ? "unchanged" : "changed";
                int remaining = Count(updated, "Carrier composition and its fallback");
                int layouts = Count(updated, "Verification seats are codex-cli only");
                output.WriteLine($"{Path.GetFileName(file)} {state} old_para_left {remaining} verification_layout {layouts}");
            }
            return 0;
        }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static int Count(string text, string value) => text.Split(value, StringSplitOptions.None).Length - 1;

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
