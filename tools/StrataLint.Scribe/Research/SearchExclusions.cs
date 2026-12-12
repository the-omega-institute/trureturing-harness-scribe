using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class SearchExclusions
{
    private const string ModernId = @"\d{4}\.\d{4,5}";
    private const string LegacyId = @"\b(?:quant-ph|math|hep-th|cond-mat|math-ph|gr-qc|nlin|cs)(?:\.[A-Z]{2})?/\d{7}\b";
    private const string Sequence = @"\bA\d{6}\b";
    private const string Heading = @"^(\*\*|Its |Route-only|Held lead|Already settled|Quick-track window|This |The |A |An |If |Exclude)";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length > 2 || args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");

        try
        {
            int status = ResearchBriefContext.Open(directory, error, out var scratch, out var main, out var remote);
            if (status != 0) return status;
            string briefs = Path.Combine(scratch, "briefs");
            string text = LaneBrief.Read(Path.Combine(briefs, "search-exclusions.md"));
            if (args.FirstOrDefault() == "--preregistrations")
            {
                string slug = Regex.Replace(Regex.Replace(remote, @"^.*github\.com[:/]", ""), @"\.git\z", "");
                text += "\n" + string.Join('\n', ReadTitles(directory, slug, error));
                args = args[1..];
            }

            var repositoryIds = new SortedSet<string>(ScalarOrder);
            if (args.Length > 0)
            {
                string window = args[0];
                if (!Regex.IsMatch(new IdentifierText(window).PatternInput, @"\A\d{4}-\d{4}\z"))
                    return Reject(error, 13, "BRIEF_ERROR window must be YYMM-YYMM");
                var bounds = window.Split('-');
                var matches = ReviewPreparation.ProcessOutput("git", directory, TextWriter.Null,
                    ["-C", main, "grep", "-h", "-o", "-E", @"(^|[^0-9.])[0-9]{4}\.[0-9]{4,5}([^0-9]|$)",
                     "origin/dev", "--", "D5", "Problems", "Library"], timeoutMilliseconds: 120_000);
                foreach (Match id in Regex.Matches(matches.Text, ModernId))
                    if (ScalarOrder.Compare(bounds[0], id.Value[..4]) <= 0 && ScalarOrder.Compare(id.Value[..4], bounds[1]) <= 0)
                        repositoryIds.Add(id.Value);
            }

            var ids = new SortedSet<string>(repositoryIds, ScalarOrder);
            var sequences = new SortedSet<string>(ScalarOrder);
            List<string> names = [];
            foreach (string line in text.Split('\n'))
            {
                var identifiers = new IdentifierText(line);
                ids.UnionWith(identifiers.Matches(@"(?<![\d.])" + ModernId + @"(?!\d)|" + LegacyId));
                sequences.UnionWith(identifiers.Matches(Sequence));
                string value = line.Trim().TrimStart('-').Trim();
                if (value.Length == 0 || Regex.IsMatch(value, Heading) ||
                    Regex.IsMatch(identifiers.PatternInput, ModernId + @"|/\d{7}|" + Sequence)) continue;
                string name = Regex.Split(value, @" — | \(|: ")[0].Trim(' ', '.', ';');
                if (name.EnumerateRunes().Count() is > 6 and <= 110) names.Add(name);
            }

            List<string> paragraphs = [
                "Exclude (already preregistered, settled, triaged or held in this repository; do not propose again). " +
                "Also check the repository's public open-problems page. arXiv identifiers: " + string.Join(", ", ids) + "."
            ];
            if (sequences.Count != 0) paragraphs.Add("OEIS sequences: " + string.Join(", ", sequences) + ".");
            if (names.Count != 0) paragraphs.Add("Items without an arXiv identifier: " + string.Join("; ", names.Distinct(StringComparer.Ordinal)) + ".");
            File.WriteAllText(Path.Combine(briefs, "search-exclusions-compact.md"), string.Join("\n\n", paragraphs) + "\n");
            output.WriteLine($"EXCL_COMPACT ids {ids.Count} repo_ids_window {repositoryIds.Count} oeis {sequences.Count} named {names.Count}");
            return 0;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 2)
        {
            bool git = e.Message.Contains("'git'", StringComparison.Ordinal);
            return Reject(error, git ? 12 : 11, git ? "BRIEF_ERROR missing tool: git" : "BRIEF_INPUT_MISSING " + e.Message);
        }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (KeyNotFoundException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT KeyError: " + e.Message); }
        catch (InvalidOperationException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT TypeError: " + e.Message); }
        catch (TimeoutException e) { return Reject(error, 16, "BRIEF_ERROR " + e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static readonly IComparer<string> ScalarOrder = Comparer<string>.Create((left, right) =>
    {
        var a = left.EnumerateRunes();
        var b = right.EnumerateRunes();
        while (a.MoveNext())
        {
            if (!b.MoveNext()) return 1;
            int difference = a.Current.Value.CompareTo(b.Current.Value);
            if (difference != 0) return difference;
        }
        return b.MoveNext() ? -1 : 0;
    });

    // The original patterns match Unicode scalar digits and use Python's alphanumeric
    // word boundary. Match one BMP representative per scalar, then return the original span.
    private sealed class IdentifierText
    {
        private readonly string source;
        private readonly List<int> offsets = [];
        internal string PatternInput { get; }

        internal IdentifierText(string value)
        {
            source = value;
            var pattern = new StringBuilder(value.Length);
            int offset = 0;
            foreach (var scalar in value.EnumerateRunes())
            {
                offsets.Add(offset);
                offset += scalar.Utf16SequenceLength;
                if (scalar.IsAscii) pattern.Append((char)scalar.Value);
                else if (Rune.IsDigit(scalar)) pattern.Append('0');
                else if (Rune.IsLetter(scalar) || Rune.IsNumber(scalar)) pattern.Append('ā');
                else pattern.Append('!');
            }
            offsets.Add(offset);
            PatternInput = pattern.ToString();
        }

        internal IEnumerable<string> Matches(string pattern)
        {
            foreach (Match match in Regex.Matches(PatternInput, pattern))
                yield return source[offsets[match.Index]..offsets[match.Index + match.Length]];
        }
    }

    private static IEnumerable<string> ReadTitles(string directory, string slug, TextWriter error)
    {
        HashSet<long> issues = [];
        foreach (string query in new[] { "Preregister in:title", "preregistration in:title" })
        {
            var result = ReviewPreparation.ProcessOutput("gh", directory, error,
                ["issue", "list", "-R", slug, "--state", "open", "--search", query, "--limit", "500", "--json", "number,title"]);
            if (result.Code != 0) throw new IOException($"gh issue list exited {result.Code}");
            using var records = JsonDocument.Parse(result.Text);
            foreach (var issue in records.RootElement.EnumerateArray())
            {
                long number = issue.GetProperty("number").GetInt64();
                string title = issue.GetProperty("title").GetString() ?? throw new InvalidOperationException("Expected an issue title");
                if (issues.Add(number)) yield return title;
            }
        }
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
