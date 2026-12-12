using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class StageBPreparation
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly (string Name, string Heading, bool Separate)[] Blocks =
    [
        ("lean-report", "One lean-report producer per machine", true),
        ("scoped-doors", "Report kinds at the freeze doors", true),
        ("ci-gate", "No local full gate; the required CI check is the gate", true),
        ("dossier-sections", "Problems dossier sections (binding)", false),
        ("frozen-state-contract", "Frozen ledger contract (binding", false),
        ("sync-before-emit", "Sync with dev before the first emit", false),
        ("one-builder-commit", "One builder commit for the door output (binding", false),
        ("reuse-sweep", "Reuse sweep before the door", false)
    ];
    private const string LaneHeading = "\n## Lane target (binding in Stage B: every dossier, Triage, Library and placement requirement below must be delivered; a later mirror-check fix or orchestrator note overrides it where they conflict)\n\n";
    private const string NotesHeading = "\n## Orchestrator notes (they override a mirror-check fix where the two conflict)\n";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length != 3) return Reject(error, 10, "BRIEF_ERROR --prepare LANE NYXID_SEAT MIRROR_FLIGHT");
        try
        {
            int initialized = StagedPreparation.Initialize(directory, error, out string scratch, out string main);
            if (initialized != 0) return initialized;
            string lane = args[0], seat = args[1], flight = args[2];
            if (!StagedPreparation.IsName(lane)) return Reject(error, 13, "PIPELINE_INVALID_NAME " + lane);
            if (seat is not ("architecture" or "quality")) return Reject(error, 13, "PIPELINE_INVALID_INPUT seat must be architecture or quality");
            string? regenerate = Environment.GetEnvironmentVariable("REGEN");
            if (regenerate is not (null or "" or "0" or "1")) return Reject(error, 13, "PIPELINE_INVALID_INPUT REGEN must be 0 or 1");
            string specPath = Path.Combine(scratch, "lanes", lane + ".json");
            if (!File.Exists(specPath)) return Reject(error, 11, "PIPELINE_INPUT_MISSING " + specPath);
            var laneSpec = LaneBrief.ReadSpec(LaneBrief.Read(specPath));
            string worktree = Path.GetFullPath(laneSpec["worktree"], main);
            if (!Directory.Exists(worktree)) return Reject(error, 11, "BRIEF_ERROR worktree missing: " + worktree);
            var blocks = new Dictionary<string, string>(StringComparer.Ordinal);
            string briefs = Path.Combine(scratch, "briefs");
            string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
            if (!string.IsNullOrEmpty(prefix) && !char.IsAsciiLetterOrDigit(prefix[0]))
            {
                error.WriteLine("BRIEF_ERROR invalid name: " + prefix);
                return Reject(error, 11, "PIPELINE_INPUT_MISSING ");
            }
            foreach (var (name, _, _) in Blocks)
            {
                string resource = name + "-block", over = Path.Combine(briefs, resource + ".md");
                try { blocks[name] = File.Exists(over) ? Utf8.GetString(File.ReadAllBytes(over)) : LaneBrief.Template(resource, "StagedPreparation"); }
                catch (DecoderFallbackException e)
                {
                    error.WriteLine("BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message);
                    return Reject(error, 11, "PIPELINE_INPUT_MISSING ");
                }
            }
            string? note = Environment.GetEnvironmentVariable("ORCH_NOTE");
            if (!string.IsNullOrEmpty(note) && !File.Exists(Path.GetFullPath(note, directory)))
                return Reject(error, 11, "PIPELINE_INPUT_MISSING " + note);
            if (regenerate != "0" && StagedPreparation.RunSelected(directory, output, error, "staged-preparation", "staged-preparation",
                "prepare-stage-briefs", [lane,seat], StagedPreparation.Run) != 0) return 3;
            string? configured = Environment.GetEnvironmentVariable("SSHX_HOME");
            string flights = !string.IsNullOrEmpty(configured) ? Path.GetFullPath(configured,directory) :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sshx");
            int located = Result(flights, flight, "mirror", error, out string mirror);
            if (located != 0) return located;
            if (StagedPreparation.RunSelected(directory, output, error, "mirror-findings", "mirror-findings", "fill-mirror-fixes",
                [scratch,lane,mirror], MirrorFindings.Run) != 0) return 3;

            string file = Path.Combine(briefs,$"impl-op-w1-{lane}.stageB.filled.md");
            foreach (var entry in Blocks[..^1]) AddBlock(file, blocks[entry.Name], entry.Heading, entry.Separate);
            string verdict;
            try
            {
                using var result = JsonDocument.Parse(LaneBrief.Read(mirror));
                JsonElement head = result.RootElement;
                if (head.TryGetProperty("conclusion", out var conclusion)) head = conclusion;
                verdict = Verdict(head).TrimEnd('\n');
            }
            catch (Exception e) when (e is InvalidOperationException or JsonException)
            {
                return Reject(error, 1, "Traceback reading mirror verdict: " + e.Message);
            }
            File.AppendAllText(file, LaneHeading + laneSpec["target_md"].Trim() + "\n", Utf8);
            var reuse = Blocks[^1];
            AddBlock(file, blocks[reuse.Name], reuse.Heading, reuse.Separate);
            if (!string.IsNullOrEmpty(note) && File.Exists(Path.GetFullPath(note, main)))
            {
                File.AppendAllText(file, NotesHeading, Utf8);
                using var writer = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
                using var reader = File.OpenRead(Path.GetFullPath(note,main));
                reader.CopyTo(writer);
            }
            string? judgement = Environment.GetEnvironmentVariable("JF_FLIGHT");
            if (!string.IsNullOrEmpty(judgement))
            {
                int found = Result(flights, judgement, "judgement", error, out string path);
                if (found != 0) return found;
                try { File.AppendAllText(file, Judgement(path), Utf8); }
                catch (Exception e) when (e is InvalidOperationException or JsonException or DecoderFallbackException or MirrorFindings.InvalidResult)
                { return Reject(error, 1, "Traceback reading judgement findings: " + e.Message); }
            }
            File.AppendAllText(file, $"\n## Pre-freeze review identity\nThe mirror-check seat for this lane is codex-cli flight `{flight}` (verdict {verdict}; any blocking findings are listed under \"Mirror-check fixes\" and must all be applied before the doors). Use this id in the PR body sentence (a).\n", Utf8);
            return StagedPreparation.RunSelected(directory, output, error, "brief-door-base", "brief-door-base", "fix-brief-door-base",
                [file], BriefDoorBase.Run);
        }
        catch (LaneBrief.BriefInputException e) { return Reject(error, 13, "BRIEF_ERROR " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (InvalidDataException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "PIPELINE_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "PIPELINE_IO_ERROR " + e.Message); }
        catch (Win32Exception) { return Reject(error, 12, "PIPELINE_TOOL_MISSING git"); }
    }

    private static int Result(string flights, string id, string role, TextWriter error, out string path)
    {
        path = "";
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{24}\z"))
            return Reject(error, 16, "PIPELINE_DATA_ERROR invalid flight id");
        path = LatestResult(flights, id) ?? "";
        return path.Length > 0 ? 0 : Reject(error, 11, $"PIPELINE_INPUT_MISSING {role} result {id}");
    }

    internal static string? LatestResult(string flights, string id)
    {
        string path = "";
        string folder = Path.Combine(flights,id);
        BigInteger newest = -1;
        if (Directory.Exists(folder))
        {
            foreach (string attempt in Directory.EnumerateDirectories(folder, "attempt-*"))
            {
                string number = Path.GetFileName(attempt)["attempt-".Length..];
                if (number.Length == 0 || number.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) != UnicodeCategory.DecimalDigitNumber)) continue;
                string candidate = Path.Combine(attempt, "result.json");
                if (!File.Exists(candidate)) continue;
                BigInteger parsed = 0;
                foreach (Rune rune in number.EnumerateRunes()) parsed = parsed * 10 + (int)Rune.GetNumericValue(rune);
                if (parsed > newest || (parsed == newest && string.CompareOrdinal(candidate,path) > 0))
                {
                    newest = parsed;
                    path = candidate;
                }
            }
        }
        return path.Length == 0 ? null : path;
    }

    private static string Verdict(JsonElement conclusion) => MirrorFindings.PythonText(
        conclusion.TryGetProperty("verdict",out var verdict) ? verdict : default);

    private static string Judgement(string path)
    {
        using var document = JsonDocument.Parse(LaneBrief.Read(path));
        var lines = new List<string> { "", "## Judgement-form fixes (pre-freeze §3.2 seat)" };
        JsonElement value = document.RootElement;
        bool contains = value.TryGetProperty("conclusion",out var conclusion);
        string verdict = contains ? Verdict(conclusion) : "None";
        lines.Add($"Verdict: {verdict}. Apply these before the doors; a declaration judged bind-only must be inlined as a `have` (or removed) and every `proof_shape` in the second comment block and the PR body must match the judgement:");
        List<JsonElement> findings = contains && conclusion.TryGetProperty("blocking_findings",out var properties) ?
            MirrorFindings.Entries(properties) : [];
        for (int i = 0; i < findings.Count; i++) lines.Add($"{i + 1}. {MirrorFindings.Format(findings[i], json: true)}");
        if (findings.Count == 0) lines.Add("(no blocking findings)");
        return string.Join('\n',lines) + "\n";
    }

    private static void AddBlock(string path, string content, string heading, bool separate)
    {
        // The shell appended the original override bytes, including CRLF, until the final door pass normalized them.
        if (!LaneBrief.Read(path).Contains(heading, StringComparison.Ordinal))
            File.AppendAllText(path, (separate ? "\n" : "") + content, Utf8);
    }

    private static int Reject(TextWriter error, int code, string message) { error.WriteLine(message); return code; }
}
