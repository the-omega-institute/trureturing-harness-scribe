using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class StageBHead
{
    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args is not [var lane] || lane.StartsWith("--invalid", StringComparison.Ordinal))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        try
        {
            int context = ResearchBriefContext.Open(directory, error, out string scratch);
            if (context != 0) return context;
            string specPath = $"{scratch}/lanes/{lane}.json";
            if (!File.Exists(specPath))
                return Reject(error, 11, "BRIEF_ERROR missing input: " + specPath);
            var spec = LaneBrief.ReadSpec(LaneBrief.Read(specPath));
            string target = spec["target_md"];
            var issue = Regex.Match(target, @"issue \*\*#(\d+)\*\*");
            var settlement = Regex.Match(target, @"Settlement: \*\*(\w+)\*\*");
            if (!issue.Success || !settlement.Success)
                return Reject(error, 13, "BRIEF_INVALID_INPUT AttributeError: missing issue or settlement");
            var dossier = Regex.Match(target, @"`Problems/([a-z0-9-]+)\.md`");
            if (!dossier.Success)
                return Reject(error, 13, "BRIEF_ERROR NO_DOSSIER_NAME");
            var note = Regex.Match(target, @"\*\*Library note\.\*\* (One note for [^,.(]+)");
            bool refuted = settlement.Value.Contains("Refuted", StringComparison.Ordinal);
            string kind = refuted ? "Refuted" : "Proved";
            string module = spec["module"];
            var generality = Regex.Match(target, @"`generality: ([GIE])`");
            string modulePath = Path.GetFullPath(Path.Combine(spec["worktree"], module + ".lean"), directory);
            if (File.Exists(modulePath))
            {
                var header = Regex.Match(LaneBrief.Read(modulePath), @"^\s*generality: ([GIE])\s*$", RegexOptions.Multiline);
                if (header.Success) generality = header;
            }

            string head = Regex.Replace(LaneBrief.Template("Head", "StageBHead"), @"\{\{(\w+)\}\}", token => token.Groups[1].Value switch
            {
                "lane" => lane, "issue" => issue.Groups[1].Value, "tree" => spec["worktree"], "branch" => spec["branch"],
                "module" => module, "settlement" => kind, "delivery" => refuted ? "refutation" : "module",
                "generality" => generality.Success ? generality.Groups[1].Value : "I",
                "utility" => refuted ? "`utility: kind=certified-instance; basis=refutes=…`" : "`utility: none`",
                "exemption" => refuted ? " The designated refutation `result` is exempt (CLAUDE.md §3.9)." : "",
                "note" => note.Success ? note.Groups[1].Value.Replace("One note for", "the Library note for", StringComparison.Ordinal).Trim() : "the Library note",
                "dossier" => dossier.Groups[1].Value, "scope" => LaneBrief.Template("BuildScope", "StageSplit"),
                "provenance" => Environment.GetEnvironmentVariable("OP_PROVENANCE_MD") ?? "",
                _ => throw new InvalidDataException("unknown implementation-head field: " + token.Value)
            });
            File.WriteAllText($"{scratch}/briefs/implb-{lane}-r1.head.md", head + "\n");
            output.WriteLine($"HEAD_OK {lane} {issue.Groups[1].Value} {kind} {module}");
            return 0;
        }
        catch (LaneBrief.BriefInputException e) { return Reject(error, 13, "BRIEF_ERROR " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (InvalidDataException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
