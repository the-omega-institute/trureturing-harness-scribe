using System.ComponentModel;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class ReworkBrief
{
    // The two blank lines between selected appendices are part of the original seat input.
    private static readonly string[] Appendices =
    [
        "escape-audit", "reuse-sweep", "no-preflight", "frozen-state-contract", "stageb-body-rules",
        "actions-cache", "scoped-doors", "dossier-sections", "ci-gate", "rework-mirror", "stagea-scribe-build"
    ];

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error,
        string? scratch = null, string? repository = null)
    {
        if (args is not [var specFile] || specFile.StartsWith("--invalid", StringComparison.Ordinal))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        scratch ??= Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(scratch)) return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        scratch = Path.GetFullPath(scratch, directory);
        if (!Directory.Exists(scratch)) return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + scratch);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && (!char.IsAsciiLetterOrDigit(prefix[0]) || !StagedPreparation.IsName(prefix)))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);

        try
        {
            repository ??= Environment.GetEnvironmentVariable("SCRIBE_REVIEW_REPOSITORY") ?? directory;
            foreach (string[] check in new[] { new[] { "worktree", "list", "--porcelain" }, new[] { "remote", "get-url", "origin" } })
            {
                var git = ReviewPreparation.ProcessOutput("git", repository, error, check);
                if (git.Code != 0) return Reject(error, 16, "BRIEF_IO_ERROR git " + string.Join(' ', check) + " exited " + git.Code);
            }
            string input = Path.GetFullPath(specFile, directory);
            using var doc = JsonDocument.Parse(LaneBrief.Read(input));
            JsonElement spec = doc.RootElement;
            if (spec.ValueKind != JsonValueKind.Object) return Reject(error, 13, "BRIEF_INVALID_INPUT TypeError: expected a rework specification object");
            JsonElement Field(string key) => spec.TryGetProperty(key, out var value) ? value : throw new KeyNotFoundException(key);
            string lane = MirrorFindings.PythonText(Field("lane"));
            string laneDir = Path.Combine(scratch, "lanes");
            var prior = Directory.Exists(laneDir)
                ? Directory.EnumerateFileSystemEntries(laneDir)
                    .Where(path => FileSystemName.MatchesSimpleExpression("rework-" + lane + "*.json", Path.GetFileName(path), false)
                        && Resolved(path) != Resolved(input))
                    .Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray() : [];
            if (prior.Length >= 2 && !(spec.TryGetProperty("mathematical_defect", out var defect) && MirrorFindings.Truthy(defect)))
            {
                string names = MirrorFindings.PythonText(JsonSerializer.SerializeToElement(prior));
                return Reject(error, 13, $"BRIEF_ERROR REDO_LIMIT lane {lane}: {prior.Length} prior redo specs {names}; CLAUDE.md §3.6 ④ stops the lane at the third non-mathematical redo. Set \"mathematical_defect\": \"<the mathematical finding>\" in the spec only when the redo fixes mathematics.");
            }

            string briefs = Path.Combine(scratch, "briefs");
            string Block(string name)
            {
                string file = name + "-block";
                string local = Path.Combine(briefs, file + ".md");
                if (File.Exists(local)) return LaneBrief.Read(local);
                string group = name is "actions-cache" or "rework-mirror" ? "ReworkBrief" : "StagedPreparation";
                return LaneBrief.Template(file, group);
            }

            string goal = LaneBrief.Read(Path.Combine(briefs, "goal-artifact.yaml")).TrimEnd();
            string report = Block("lean-report");
            string rows = StandingRows(Field("standing_rows"));
            string body = Regex.Replace(LaneBrief.Template("Body", "ReworkBrief"), @"\{\{([a-z_]+)\}\}", match =>
                match.Groups[1].Value switch
                {
                    "goal" => goal, "lean_report" => report, "rows" => rows,
                    "build_scope" => LaneBrief.Template("BuildScope", "StageSplit"),
                    var key => MirrorFindings.PythonText(Field(key))
                });
            var text = new StringBuilder(body);
            foreach (string name in Appendices)
            {
                if (name is "ci-gate" or "stagea-scribe-build") text.Append('\n');
                string block = Block(name);
                text.Append(name == "actions-cache" ? block.Replace("<PR>", MirrorFindings.PythonText(Field("pr")), StringComparison.Ordinal) : block);
            }
            string destination = Path.Combine(briefs, $"rework-{lane}.md");
            File.WriteAllText(destination, text.ToString());
            output.WriteLine($"{destination} {body.EnumerateRunes().Count()}");
            return 0;
        }
        catch (KeyNotFoundException e) { return Reject(error, 13, $"BRIEF_INVALID_INPUT KeyError: '{e.Message}'"); }
        catch (InvalidDataException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT TypeError: " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (Win32Exception e) { return Reject(error, 12, "BRIEF_ERROR missing tool: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string StandingRows(JsonElement rows)
    {
        if (rows.ValueKind == JsonValueKind.String)
            return string.Join('\n', rows.GetString()!.EnumerateRunes().Select(rune => rune.ToString()));
        if (rows.ValueKind == JsonValueKind.Object)
            return string.Join('\n', rows.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal));
        if (rows.ValueKind != JsonValueKind.Array) throw new InvalidDataException("can only join an iterable");
        return string.Join('\n', rows.EnumerateArray().Select((row, i) =>
            row.ValueKind == JsonValueKind.String ? row.GetString() : throw new InvalidDataException($"sequence item {i}: expected str instance")));
    }

    private static string Resolved(string path) => new FileInfo(path).ResolveLinkTarget(true)?.FullName ?? path;

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
