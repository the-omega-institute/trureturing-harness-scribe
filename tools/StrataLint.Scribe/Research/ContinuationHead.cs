using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class ContinuationHead
{
    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length < 6 || args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        try
        {
            int context = ResearchBriefContext.Open(directory, error, out string scratch);
            if (context != 0) return context;
            string flight = args[3];
            if (!Regex.IsMatch(flight, @"\A[0-9a-f]{24}\z"))
                return Reject(error, 13, "BRIEF_ERROR invalid flight id");
            string? sshx = Environment.GetEnvironmentVariable("SSHX_HOME");
            string home = Path.GetFullPath(sshx ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sshx"), directory);
            string? envelope = StageBPreparation.LatestResult(home, flight);
            if (envelope == null)
                return Reject(error, 11, "BRIEF_ERROR missing result: " + flight);
            using var document = JsonDocument.Parse(LaneBrief.Read(envelope), new JsonDocumentOptions { MaxDepth = 1000 });
            JsonElement findings = Required(Required(document.RootElement, "conclusion"), "blocking_findings");
            if (findings.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.String))
                return Reject(error, 13, "BRIEF_INVALID_INPUT TypeError: blocking_findings must be iterable");
            List<JsonElement> entries = MirrorFindings.Entries(findings);
            var rows = new List<string>();
            foreach (var finding in entries)
            {
                if (finding.ValueKind != JsonValueKind.Object)
                    return Reject(error, 13, "BRIEF_INVALID_INPUT AttributeError: finding has no attribute 'get'");
                JsonElement location = First(finding, "file_line", "locations");
                JsonElement evidence = First(finding, "compiled_route", "evidence");
                string note = MirrorFindings.Truthy(evidence)
                    ? $" (evidence: {Limit(Form(evidence), 500)}; adapt only as far as the compiler needs)" : "";
                string claim = finding.TryGetProperty("claim", out var c) ? Form(c) : "";
                string fix = finding.TryGetProperty("fix", out var f) ? Form(f) : "";
                rows.Add($"   {rows.Count + 1}. **`{Limit(Form(location), 300)}`.** {claim}\n      - **Fix{note}.** {fix}");
            }
            string ownerList = string.Join(", ", args.Skip(6).Select(owner => $"`{owner}`"));
            var values = new Dictionary<string,string>(StringComparer.Ordinal)
            {
                ["suffix"] = args[2], ["lane"] = args[0], ["issue"] = args[1], ["worktree"] = args[4],
                ["envelope"] = envelope, ["count"] = rows.Count.ToString(CultureInfo.InvariantCulture),
                ["items"] = string.Join('\n', rows), ["owners"] = ownerList.Length == 0 ? "" : $" (the touched owners {ownerList} included)"
            };
            string header = Regex.Replace(LaneBrief.Template("Head", "Continuation"), @"\{\{([a-z]+)\}\}", m => values[m.Groups[1].Value]);
            string block = Path.Combine(scratch, "briefs", "self-sweep-block.md");
            string sweep = File.Exists(block) ? LaneBrief.Read(block) : LaneBrief.Template("self-sweep-block", "Continuation");
            File.WriteAllText(Path.GetFullPath(args[5], directory), header + sweep + "\n---\n\n");
            output.WriteLine($"CONT_HEAD_OK {rows.Count} {args[5]}");
            return 0;
        }
        catch (KeyNotFoundException e) { return Reject(error, 13, $"BRIEF_INVALID_INPUT KeyError: '{e.Message}'"); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (Win32Exception e) { return Reject(error, 12, "BRIEF_ERROR missing tool: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (InvalidOperationException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT TypeError: " + e.Message); }
    }

    private static JsonElement Required(JsonElement value, string key) =>
        value.TryGetProperty(key, out var result) ? result : throw new KeyNotFoundException(key);

    private static JsonElement First(JsonElement finding, string first, string second)
    {
        if (finding.TryGetProperty(first, out var primary) && MirrorFindings.Truthy(primary)) return primary;
        return finding.TryGetProperty(second, out var secondary) && MirrorFindings.Truthy(secondary) ? secondary : default;
    }

    private static string Form(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined => "", JsonValueKind.String => value.GetString()!, _ => MirrorFindings.Format(value, json: true)
    };

    private static string Limit(string text, int maximum) => string.Concat(text.EnumerateRunes().Take(maximum));

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
