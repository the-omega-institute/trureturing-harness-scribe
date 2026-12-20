using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class ProbeLane
{
    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args is not [var key, var issue, var settlement, var module, var tree, var flight, var slug, var subject] ||
            args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        try
        {
            int code = ResearchBriefContext.Open(directory, error, out var scratch, out var main, out var remote);
            if (code != 0) return code;
            if (!Regex.IsMatch(key, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z")) return Reject(error, 13, "BRIEF_ERROR invalid name: " + key);
            if (!Regex.IsMatch(issue, @"\A[1-9][0-9]*\z")) return Reject(error, 13, "BRIEF_ERROR positive issue number required");
            if (settlement is not ("Proved" or "Refuted")) return Reject(error, 13, "BRIEF_ERROR settlement must be Proved or Refuted");
            if (!Regex.IsMatch(module, @"\AD5(?:/[A-Za-z_][A-Za-z0-9_]*)+\z"))
                return Reject(error, 13, "BRIEF_ERROR one extension-free D5 module path required");
            if (!Regex.IsMatch(slug, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")) return Reject(error, 13, "BRIEF_ERROR invalid dossier slug");
            if (string.IsNullOrWhiteSpace(subject) || subject.IndexOfAny(['\n', '\r']) >= 0)
                return Reject(error, 13, "BRIEF_ERROR single-line commit subject required");
            string worktree = StagedPreparation.PhysicalPath(Path.IsPathRooted(tree) ? tree : Path.Combine(main, tree));
            if (!Directory.Exists(worktree)) return Reject(error, 11, "BRIEF_ERROR worktree missing: " + worktree);
            if (!Regex.IsMatch(flight, @"\A[0-9a-f]{24}\z")) return Reject(error, 13, "BRIEF_ERROR invalid flight id");
            string home = Environment.GetEnvironmentVariable("SSHX_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sshx");
            string? envelope = StageBPreparation.LatestResult(StagedPreparation.PhysicalPath(Path.IsPathRooted(home) ? home : Path.Combine(directory, home)), flight);
            if (envelope == null) return Reject(error, 11, "BRIEF_ERROR missing result: " + flight);
            using var doc = JsonDocument.Parse(LaneBrief.Read(envelope), new JsonDocumentOptions { MaxDepth = 1000 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Reject(error, 13, "BRIEF_INVALID_INPUT AttributeError: expected result object");
            if (!root.TryGetProperty("conclusion", out var result) || result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("module_plan", out var plan) || !MirrorFindings.Truthy(plan) ||
                !result.TryGetProperty("triage", out var triage))
                return Reject(error, 13, "BRIEF_ERROR probe conclusion requires module_plan and triage");
            if (plan.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) || triage.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                return Reject(error, 13, "BRIEF_ERROR invalid module_plan or triage");
            var sources = new List<string>();
            if (result.TryGetProperty("scratch_files", out var files) && MirrorFindings.Truthy(files))
            {
                if (files.ValueKind != JsonValueKind.Array) return Reject(error, 13, "BRIEF_ERROR scratch_files must contain named paths");
                foreach (var file in files.EnumerateArray())
                {
                    if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("path", out var name) || name.ValueKind != JsonValueKind.String)
                        return Reject(error, 13, "BRIEF_ERROR scratch_files must contain named paths");
                    string role = file.TryGetProperty("role", out var value) ? MirrorFindings.PythonText(value) : "";
                    sources.Add($"  - `{name.GetString()}`: {role}");
                }
            }
            string repository = Regex.Replace(Regex.Replace(remote, @"^.*github\.com[:/]", ""), @"\.git\z", "");
            var response = ReviewPreparation.ProcessOutput("gh", directory, TextWriter.Null,
                ["issue", "view", issue, "-R", repository, "--json", "title", "-q", ".title"]);
            if (response.Code != 0) return Reject(error, 16, "BRIEF_ERROR cannot read preregistration title");
            string title = response.Text.Trim();
            if (title.Length == 0) return Reject(error, 13, "BRIEF_ERROR empty preregistration title");
            int divider = title.IndexOf(": ", StringComparison.Ordinal);
            string shortTitle = divider < 0 ? title : title[(divider + 2)..];
            var fields = new Dictionary<string, string> {
                ["short"] = shortTitle, ["settle"] = settlement, ["issue"] = issue, ["scratch"] = string.Join('\n', sources),
                ["env"] = envelope, ["plan"] = Indented(plan), ["module"] = module, ["slug"] = slug, ["triage"] = Indented(triage)
            };
            string target = Regex.Replace(LaneBrief.Template("Target", "ProbeLane"), "@([a-z]+)@", match => fields[match.Groups[1].Value]);
            var spec = JsonSerializer.SerializeToElement(new Dictionary<string, string> {
                ["lane"] = key, ["title"] = $"{shortTitle} ({settlement.ToLowerInvariant()})", ["worktree"] = worktree,
                ["branch"] = "lane/math/op-" + key, ["module"] = module, ["gid"] = module + ".result",
                ["commit_subject"] = subject, ["target_md"] = target
            });
            string lanes = Path.Combine(scratch, "lanes");
            Directory.CreateDirectory(lanes);
            ReplaceFile(Path.Combine(lanes, key + ".json"), Indented(spec) + "\n");
            ReplaceFile(Path.Combine(lanes, key + ".target.md"), target);
            output.WriteLine($"LANE {key} {target.EnumerateRunes().Count()}");
            return 0;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 2) { return Reject(error, 12, "BRIEF_ERROR missing tool: " + (e.Message.Contains("'gh'", StringComparison.Ordinal) ? "gh" : "git")); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string Indented(JsonElement value, int depth = 0)
    {
        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return MirrorFindings.Format(value, json: true);
        bool obj = value.ValueKind == JsonValueKind.Object;
        var entries = obj
            ? value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Select(key =>
                MirrorFindings.Quote(key, json: true) + ": " + Indented(value.GetProperty(key), depth + 1))
            : value.EnumerateArray().Select(item => Indented(item, depth + 1));
        string pad = new(' ', depth);
        string body = string.Join(",\n" + pad + " ", entries);
        return (obj ? "{" : "[") + (body.Length == 0 ? "" : "\n" + pad + " " + body + "\n" + pad) + (obj ? "}" : "]");
    }

    private static void ReplaceFile(string path, string value)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, value);
        File.Move(temp, path, overwrite: true);
    }

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
