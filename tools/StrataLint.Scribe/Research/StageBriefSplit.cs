using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class StageBriefSplit
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string OriginalTitle = "(probe-verified; deposit; open the PR, no auto-merge)";
    private const string CanonicalTitle = "(probe-verified; same-PR deposit; open the PR, no auto-merge)";
    private const string StageATitle = "(STAGE A: module + mirror only — no doors; a mirror-check seat and a Stage-B doors seat follow)";
    private const string StageBTitle = "(STAGE B: doors only — the module, mirror and emitted md are ALREADY in the worktree, uncommitted, and passed a read-only mirror check; run the doors, one builder commit, late dedupe, push, PR)";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length is < 5 or > 6 || args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        string scratch = Path.Combine(directory, args[0]), lane = args[1];
        if (!Directory.Exists(scratch))
            return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + args[0]);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !Regex.IsMatch(prefix, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);
        string seat = args.Length == 6 ? args[5] : "";
        if (seat is not ("" or "architecture" or "quality"))
            return Reject(error, 13, $"BRIEF_ERROR NYXID_SEAT must be architecture or quality, got '{seat}'");
        string briefs = Path.Combine(scratch, "briefs");
        string input = Path.Combine(briefs, $"impl-op-w1-{lane}.md");
        if (!File.Exists(input)) return Reject(error, 13, "BRIEF_ERROR missing required input: " + input);
        try
        {
            string original = LaneBrief.Read(input);
            int stepsStart = original.IndexOf("## Steps", StringComparison.Ordinal);
            int envelopeStart = original.IndexOf("## Result envelope", StringComparison.Ordinal);
            if (stepsStart < 0 || envelopeStart < 0)
                return Reject(error, 13, "BRIEF_INVALID_INPUT ValueError: substring not found");
            string preface = original[..stepsStart], envelope = original[envelopeStart..];
            string steps = original.Substring(stepsStart, Math.Max(0, envelopeStart - stepsStart));
            int deposit = steps.IndexOf("\n5. **Deposit**", StringComparison.Ordinal);
            if (deposit < 0) return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: step 5 anchor not found");
            var values = new Dictionary<string, string> {
                ["wt"] = args[2], ["branch"] = args[3], ["module"] = args[4], ["nyx"] = seat,
                ["other"] = seat == "architecture" ? "quality" : "architecture"
            };
            string scope = Resource("BuildScope");
            string a = ReplaceTitle(preface, StageATitle) + "\n" + scope + "\n\n" +
                steps[..deposit] + Resource("StageAStop");
            string bHead = ReplaceTitle(preface.Split('\n', 2)[0], StageBTitle);
            string goal = Regex.Match(preface, @"## GoalArtifact.*?(?=\n## |\z)", RegexOptions.Singleline).Value;
            if (goal.Length > 0) goal += "\n\n";
            string later = "## Steps (Stage B — doors)\n" + steps[(deposit + 1)..];
            int push = later.IndexOf("\n7. `git push", StringComparison.Ordinal);
            if (push >= 0 && !later.Contains("6′.", StringComparison.Ordinal))
            {
                var optional = Regex.Matches(LaneBrief.Template("Implementation"),
                    @"\n6[′″]\. \*\*.*?(?=\n[0-9]+[′″]?\. |\n## )", RegexOptions.Singleline);
                later = later.Insert(push, string.Concat(optional.Select(match => match.Value)));
            }
            string layout = seat == "" ? "" : Fill(Resource("ReviewLayout"), values);
            string b = bHead + "\n\n" + scope + Fill(Resource("StageBIntro"), values) + goal + layout + later + envelope;
            string mirror = Regex.Replace(Resource("MirrorCheck"), @"__[A-Z][A-Z0-9_]*__", token => token.Value switch
            {
                "__LANE__" => lane, "__WORKTREE__" => args[2], "__BRANCH__" => args[3], "__MODULE__" => args[4],
                _ => throw new InvalidDataException("unknown mirror-check template token: " + token.Value)
            });
            File.WriteAllText(Path.Combine(briefs, $"impl-op-w1-{lane}.stageA.md"), a, Utf8);
            File.WriteAllText(Path.Combine(briefs, $"impl-op-w1-{lane}.stageB.md"), b, Utf8);
            File.WriteAllText(Path.Combine(briefs, $"mirror-check-{lane}.md"), mirror, Utf8);
            output.WriteLine($"stageA {a.EnumerateRunes().Count()} stageB {b.EnumerateRunes().Count()} mirror-check {mirror.EnumerateRunes().Count()}");
            return 0;
        }
        catch (InvalidDataException e) { return Reject(error, 13, "BRIEF_ERROR " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string ReplaceTitle(string text, string stageTitle)
    {
        int newline = text.IndexOf('\n');
        int titleEnd = newline < 0 ? text.Length : newline;
        if (text.AsSpan(0, titleEnd).EndsWith(CanonicalTitle, StringComparison.Ordinal))
            return text[..(titleEnd - CanonicalTitle.Length)] + stageTitle + text[titleEnd..];
        return text.Replace(OriginalTitle, stageTitle, StringComparison.Ordinal);
    }

    private static string Resource(string name) => LaneBrief.Template(name, "StageSplit");

    private static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        Regex.Replace(template, @"\{\{(\w+)\}\}", match => values[match.Groups[1].Value]);

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
