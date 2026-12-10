using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class MirrorFindings
{
    private const string Marker = "<<MIRROR_FIXES>>";
    internal sealed class InvalidResult(string message) : Exception(message);

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length != 3 || args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        string scratch = Path.Combine(directory, args[0]);
        string? resolved = args[0].Length > 0 ? args[0] : Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(resolved)) return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        if (!Directory.Exists(Path.Combine(directory, resolved)))
            return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + Path.GetFullPath(resolved, directory));
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !Regex.IsMatch(prefix, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);
        try
        {
            using var doc = JsonDocument.Parse(LaneBrief.Read(Path.Combine(directory, args[2])), new JsonDocumentOptions { MaxDepth = 1000 });
            var result = doc.RootElement;
            var conclusion = Get(result, "conclusion");
            if (!Truthy(conclusion)) conclusion = result;
            var verdict = Get(conclusion, "verdict");
            var blocking = Entries(Get(conclusion, "blocking_findings"));
            var advisory = Entries(Get(conclusion, "advisory_findings"));
            string label = PythonText(verdict);
            var lines = new List<string>();
            if (verdict.ValueKind == JsonValueKind.String && label == "approve" && blocking.Count == 0)
                lines.Add("(mirror check APPROVED — no fixes; do not touch the .lean/.scribe.cs; regenerate the .md only via `make emit`.)");
            else
            {
                lines.Add($"Mirror check verdict: {label}. Apply EXACTLY these fixes to the Scribe source (and Lean only if a fix names it), then `make emit` and read the emitted .md value by value:");
                for (int i = 0; i < blocking.Count; ++i)
                {
                    var finding = blocking[i];
                    string text = finding.ValueKind == JsonValueKind.Object
                        ? $"[{Field(finding,"file_line")}] {Field(finding,"claim")} → FIX: {Field(finding,"fix")}" : PythonText(finding);
                    lines.Add($"{i + 1}. {text}");
                }
            }
            if (advisory.Count > 0)
                lines.Add("Advisory (fix if cheap): " + string.Join(" | ", advisory.Select(a => a.ValueKind == JsonValueKind.String ? a.GetString() : Format(a, json: true))));

            string stem = Path.Combine(scratch, "briefs", $"impl-op-w1-{args[1]}.stageB");
            string source = LaneBrief.Read(stem + ".md");
            int first = source.IndexOf(Marker, StringComparison.Ordinal);
            if (first < 0 || source.IndexOf(Marker, first + Marker.Length, StringComparison.Ordinal) >= 0)
                return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: Stage B brief must contain exactly one " + Marker);
            string dest = stem + ".filled.md";
            File.WriteAllText(dest, source.Replace(Marker, string.Join('\n', lines), StringComparison.Ordinal));
            output.WriteLine($"verdict {label} blocking {blocking.Count} advisory {advisory.Count} -> {Path.GetFileName(dest)}");
            return 0;
        }
        catch (InvalidResult e) { return Reject(error, 13, "BRIEF_INVALID_INPUT " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static JsonElement Get(JsonElement o, string key)
    {
        if (o.ValueKind != JsonValueKind.Object) throw new InvalidResult("AttributeError: expected result object");
        return o.TryGetProperty(key, out var value) ? value : default;
    }

    private static string Field(JsonElement o, string key) =>
        o.TryGetProperty(key, out var value) ? PythonText(value) : "";

    internal static bool Truthy(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
        JsonValueKind.String => value.GetString()!.Length != 0,
        JsonValueKind.Array => value.GetArrayLength() != 0,
        JsonValueKind.Object => value.EnumerateObject().Any(),
        JsonValueKind.Number => value.GetDouble() != 0,
        _ => true
    };

    internal static List<JsonElement> Entries(JsonElement value)
    {
        if (!Truthy(value)) return [];
        return value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().ToList(),
            JsonValueKind.Object => value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal)
                .Select(s => JsonSerializer.SerializeToElement(s)).ToList(),
            JsonValueKind.String => value.GetString()!.EnumerateRunes().Select(r => JsonSerializer.SerializeToElement(r.ToString())).ToList(),
            _ => throw new InvalidResult("TypeError: findings must be iterable")
        };
    }

    internal static string PythonText(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : Format(value, json: false);

    internal static string Format(JsonElement value, bool json) => value.ValueKind switch
    {
        JsonValueKind.String => Quote(value.GetString()!, json),
        JsonValueKind.Array => "[" + string.Join(", ", value.EnumerateArray().Select(x => Format(x, json))) + "]",
        JsonValueKind.Object => "{" + string.Join(", ", value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal)
            .Select(k => Quote(k, json) + ": " + Format(value.GetProperty(k), json))) + "}",
        JsonValueKind.True => json ? "true" : "True",
        JsonValueKind.False => json ? "false" : "False",
        JsonValueKind.Number => Number(value, json),
        _ => json ? "null" : "None"
    };

    private static string Number(JsonElement value, bool json)
    {
        string literal = value.GetRawText();
        if (literal.IndexOfAny(['.', 'e', 'E']) < 0) return literal == "-0" ? "0" : literal;
        double number = value.GetDouble();
        if (double.IsInfinity(number)) return (number < 0 ? "-" : "") + (json ? "Infinity" : "inf");
        string text = number.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
        if (text.Contains('e') || text.Contains('.')) return text;
        if (Math.Abs(number) >= 1e16)
        {
            string digits = text.TrimStart('-'), shorter = digits.TrimEnd('0');
            string mantissa = shorter.Length > 1 ? shorter.Insert(1,".") : shorter;
            return (number < 0 ? "-" : "") + mantissa + "e+" + (digits.Length - 1);
        }
        return text + ".0";
    }

    internal static string Quote(string text, bool json)
    {
        char q = json || (text.Contains('\'') && !text.Contains('"')) ? '"' : '\'';
        var result = new StringBuilder().Append(q);
        foreach (Rune rune in text.EnumerateRunes())
        {
            int c = rune.Value;
            if (c == q || c == '\\') result.Append('\\').Append((char)c);
            else if (c == '\n') result.Append("\\n");
            else if (c == '\r') result.Append("\\r");
            else if (c == '\t') result.Append("\\t");
            else if (json && c == '\b') result.Append("\\b");
            else if (json && c == '\f') result.Append("\\f");
            else if (json && c < 32) result.Append("\\u").Append(c.ToString("x4", CultureInfo.InvariantCulture));
            else if (!json && c != ' ' && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator)
            {
                string prefix = c <= 255 ? "\\x" : c <= 65535 ? "\\u" : "\\U";
                string format = c <= 255 ? "x2" : c <= 65535 ? "x4" : "x8";
                result.Append(prefix).Append(c.ToString(format, CultureInfo.InvariantCulture));
            }
            else result.Append(rune.ToString());
        }
        return result.Append(q).ToString();
    }

    private static int Reject(TextWriter error, int code, string message) { error.WriteLine(message); return code; }
}
