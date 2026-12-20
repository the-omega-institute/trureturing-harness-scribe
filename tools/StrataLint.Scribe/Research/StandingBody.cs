using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class StandingBody
{
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Row = new(@"^\|\s*\d+\s*\|[^|]*\|\s*[A-Za-z]+\s*\|\s*[^|]*?\s*\|\s*[^|]*?\s*\|\s*$");
    private static readonly Regex Header = new(@"^\|\s*round\s*\|");
    private static readonly Regex Layout = new(@"^Round \d+ seat layout at [^\n]*$", RegexOptions.Multiline);
    private static readonly Regex Narration = new(@"\b(asked|requested|requests|flagged|pointed out|complained|wanted|suggested|said|noted that|raised|all three seats|both seats|the seats? (?:asked|wanted))\b", IgnoreCase);
    private static readonly Regex Adjudication = new(@"\b(seat|seats|reject|rejects|rejected|approve|approves|approved|concern|concerns|read|reads|reviewer|reviewers)\b", IgnoreCase);
    private static readonly Regex Stale = new(@"[^.\n]*\b(?:Round \d+[^.\n]*\b(?:pending|awaiting|in progress)|(?:review|reviews|merge)[^.\n]*\b(?:is|are) pending)[^.\n]*\.", IgnoreCase);
    private sealed class InvalidStanding(string message) : Exception(message);

    internal static int Run(IReadOnlyList<string> arguments, string directory, TextWriter output, TextWriter error, TextReader input)
    {
        try
        {
            if (arguments is ["standing-body"])
            {
                using var snapshot = JsonDocument.Parse(input.ReadToEnd());
                JsonElement value = snapshot.RootElement;
                string updated = Render(Text(value, "body"), Text(value, "head"), Field(value, "spec"));
                output.Write(updated);
                return 0;
            }

            if (arguments is not ["append-standing", var pr, var specification] ||
                pr.StartsWith("--invalid", StringComparison.Ordinal) || specification.StartsWith("--invalid", StringComparison.Ordinal))
                return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
            int code = ResearchBriefContext.Open(directory, error, out _, out _, out string remote);
            if (code != 0) return code;
            string path = Path.GetFullPath(specification, directory);
            if (!File.Exists(path)) return Reject(error, 11, "BRIEF_ERROR missing input: " + specification);
            using var spec = JsonDocument.Parse(LaneBrief.Read(path));
            string repo = Regex.Replace(Regex.Replace(remote, @"^.*github\.com[:/]", ""), @"\.git\z", "");
            var snapshotResult = ReviewPreparation.ProcessOutput("gh", directory, error,
                ["pr", "view", pr, "-R", repo, "--json", "body,headRefOid", "-q", "."]);
            if (snapshotResult.Code != 0) return Reject(error, 16, "BRIEF_IO_ERROR gh pr view exited " + snapshotResult.Code);
            using var current = JsonDocument.Parse(snapshotResult.Text);
            string head = Text(current.RootElement, "headRefOid");
            string body = Render(Text(current.RootElement, "body"), head, spec.RootElement);
            var temporary = Directory.CreateTempSubdirectory("op-standing-");
            try
            {
                string next = Path.Combine(temporary.FullName, "body.md");
                File.WriteAllText(next, body);
                var edit = ReviewPreparation.ProcessOutput("gh", directory, TextWriter.Null,
                    ["pr", "edit", pr, "-R", repo, "--body-file", next]);
                if (edit.Code != 0) return Reject(error, 16, "BRIEF_IO_ERROR gh pr edit exited " + edit.Code);
            }
            finally { temporary.Delete(recursive: true); }
            output.WriteLine($"edited {pr} head {head}");
            return 0;
        }
        catch (InvalidStanding e) { return Reject(error, 13, "BRIEF_INVALID_INPUT " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (Win32Exception e) when (e.NativeErrorCode == 2) { return Reject(error, 12, "BRIEF_ERROR missing tool: " + (e.Message.Contains("'gh'", StringComparison.Ordinal) ? "gh" : "git")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string Render(string body, string head, JsonElement spec)
    {
        JsonElement inputRows = Field(spec, "rows"), rawTally = Field(spec, "tally"), rawNext = Field(spec, "next");
        if (inputRows.ValueKind != JsonValueKind.Array) throw new InvalidStanding("TypeError: expected a list of standing rows");
        var rows = inputRows.EnumerateArray().Select(StringValue).ToList();
        string tally = StringValue(rawTally), next = StringValue(rawNext);
        foreach (string line in rows.Append(tally).Append(next))
        {
            var match = Narration.Match(line);
            if (match.Success) throw Invalid($"PROCESS_NARRATION {MirrorFindings.Quote(match.Value, false)} in: {Limit(line, 160)}");
        }
        const string marker = "Disagreement adjudication:";
        int start = tally.IndexOf(marker, StringComparison.Ordinal);
        if (start >= 0 && Adjudication.Match(tally[(start + marker.Length)..]) is { Success: true } found)
            throw Invalid($"ADJUDICATION_NARRATION {MirrorFindings.Quote(found.Value, false)}: state the operative result only, or 'none'");
        if (Stale.Match(body) is { Success: true } stale)
            throw Invalid("STALE_STATUS sentence in body (remove it first): " + Limit(stale.Value.Trim(), 200));
        if (Regex.Match(tally, @"\ARound (\d+) tally") is { Success: true } round)
            body = Regex.Replace(body, "^Round " + Regex.Escape(round.Groups[1].Value) +
                @" tally: 0 approve, 0 reject, 0 abstain[^\n]*\n\n?", "", RegexOptions.Multiline);

        var lines = body.Split('\n').ToList();
        int lastRow = lines.FindLastIndex(line => Row.IsMatch(line));
        int insertion = lastRow + 1;
        if (lastRow < 0)
        {
            int firstHeader = lines.FindIndex(line => Header.IsMatch(line.Trim()));
            if (firstHeader < 0) throw Invalid("no standing table");
            insertion = Math.Min(firstHeader + 2, lines.Count);
        }
        lines.InsertRange(insertion, rows);
        body = string.Join('\n', lines);
        var layouts = Layout.Matches(body);
        if (layouts.Count == 0) throw Invalid("no layout line");
        Match last = layouts[^1];
        return body[..last.Index] + tally + "\n\n" + next.Replace("`HEAD`", "`" + head + "`", StringComparison.Ordinal) + body[(last.Index + last.Length)..];
    }

    private static JsonElement Field(JsonElement value, string name) =>
        value.ValueKind != JsonValueKind.Object ? throw new InvalidStanding("TypeError: expected a standing object")
        : value.TryGetProperty(name, out var field) ? field : throw new InvalidStanding($"KeyError: '{name}'");
    private static string StringValue(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? value.GetString()! : throw new InvalidStanding("TypeError: expected string or bytes-like object");
    private static string Text(JsonElement value, string name) => StringValue(Field(value, name));
    private static InvalidStanding Invalid(string reason) => new("ValueError: " + reason);
    private static string Limit(string text, int length) => string.Concat(text.EnumerateRunes().Take(length));
    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
