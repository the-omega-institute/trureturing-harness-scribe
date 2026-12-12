using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static partial class PositionalSearchCommand
{
    private const string ProgramName = "trureturing-search-brief";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Keep independent matches so two different identifiers may overlap in a title.
    private static readonly Regex[] SourceIds =
    [
        new(@"(?<![\d.])\d{4}\.\d{4,5}(?!\d)", RegexOptions.CultureInvariant),
        new(@"(?<![\w.-])[a-z]+(?:-[a-z]+)*(?:\.[A-Z]{2})?/\d{7}(?!\d)", RegexOptions.CultureInvariant),
        new(@"\bA\d{6}\b", RegexOptions.CultureInvariant),
        new(@"\bMO ?\d{5,6}\b", RegexOptions.CultureInvariant),
        new(@"\b10\.\d{4,9}/[^\s,;]+", RegexOptions.CultureInvariant)
    ];

    private sealed class Failure(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    public static int Run(IReadOnlyList<string> arguments, string workingDirectory, TextWriter output, TextWriter error)
    {
        try
        {
            if (arguments.Count is < 3 or > 5 || arguments[1].Length == 0 || arguments[2].Length == 0)
                throw new Failure(10, $"usage: {ProgramName} SEAT_ID OUT [deep|quick] [WINDOW]");

            var seat = arguments[1];
            var destination = arguments[2];
            var track = arguments.Count > 3 && arguments[3].Length != 0 ? arguments[3] : "deep";
            var window = arguments.Count == 5 ? arguments[4] : "";
            var text = track switch
            {
                "deep" when window.Length == 0 => Template("search-brief.md"),
                "deep" => throw new Failure(13, "WINDOW applies only to the quick track"),
                "quick" => Template("search-brief-quick.md").Replace("__WINDOW__", Window(window), StringComparison.Ordinal),
                _ => throw new Failure(13, $"TRACK must be deep or quick, got '{track}'")
            };

            Command(workingDirectory, "git", "fetch", "-q", "origin", "dev");
            var head = Command(workingDirectory, "git", "rev-parse", "origin/dev").TrimEnd('\n');
            var listing = OpenIssues(workingDirectory);
            if (seat.StartsWith("nyxid-oracle:", StringComparison.Ordinal))
            {
                listing = string.Join('\n', listing.Split('\n').Select(CompactRow));
                text = text.Replace("Open preregistration issues (number and title, one per line):",
                    "Open preregistration issues (number, then the source identifiers its title names, or its title cut to 70 characters):",
                    StringComparison.Ordinal);
            }

            text = text.Replace("__SEAT_ID__", seat, StringComparison.Ordinal)
                .Replace("__SHA__", head, StringComparison.Ordinal)
                .Replace("__OPEN_PREREGISTRATIONS__", listing, StringComparison.Ordinal);
            WriteMarkdown(workingDirectory, destination, text);
            output.WriteLine(FormattableString.Invariant($"RENDERED track={track} out={destination} sha={head} bytes={Utf8.GetByteCount(text)}"));
            return 0;
        }
        catch (Failure failure)
        {
            error.WriteLine($"{ProgramName}: {failure.Message}");
            return failure.Status;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            error.WriteLine($"{ProgramName}: {failure.Message}");
            return 1;
        }
    }

    private static void WriteMarkdown(string directory, string destination, string text)
    {
        // Keep the kernel's path resolution, including symlink/.. and its exact failure errno.
        var stream = Fopen(Path.Combine(directory, destination), "wb");
        if (stream == 0)
            throw new Failure(1, $"{destination}: {SystemError(Marshal.GetLastPInvokeError())}");
        var bytes = Utf8.GetBytes(text);
        int error = 0;
        try
        {
            if (Fwrite(bytes, 1, (nuint)bytes.Length, stream) != (nuint)bytes.Length)
                error = Marshal.GetLastPInvokeError();
        }
        finally
        {
            if (Fclose(stream) != 0 && error == 0)
                error = Marshal.GetLastPInvokeError();
        }
        if (error != 0)
            throw new Failure(1, $"{destination}: {SystemError(error)}");
    }

    [DllImport("libc", EntryPoint = "fopen", SetLastError = true)]
    private static extern nint Fopen([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string mode);

    [DllImport("libc", EntryPoint = "fwrite", SetLastError = true)]
    private static extern nuint Fwrite(byte[] bytes, nuint size, nuint count, nint stream);

    [DllImport("libc", EntryPoint = "fclose", SetLastError = true)]
    private static extern int Fclose(nint stream);

    private static string SystemError(int code) =>
        FormattableString.Invariant($"{new Win32Exception(code).Message} (os error {code})");

    private static string Template(string name)
    {
        using var stream = typeof(PositionalSearchCommand).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"Embedded search template missing: {name}");
        using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }

    private static string Window(string period)
    {
        if (period.Length == 0)
        {
            var now = TimeProvider.System.GetLocalNow();
            period = $"{now.AddMonths(-1).ToString("yyMM", CultureInfo.InvariantCulture)}-{now.ToString("yyMM", CultureInfo.InvariantCulture)}";
        }
        var endpoints = period.Split('-');
        if (endpoints.Length > 2 || endpoints.Any(value => value.Length != 4 || !value.All(char.IsAsciiDigit)))
            throw new Failure(13, $"WINDOW must be YYMM or YYMM-YYMM, got '{period}'");
        var first = endpoints[0];
        var last = endpoints[^1];
        if (string.CompareOrdinal(last, first) < 0)
            throw new Failure(13, $"WINDOW end {last} precedes start {first}");
        static string Month(string value)
        {
            var year = 2000 + int.Parse(value[..2], CultureInfo.InvariantCulture);
            var month = int.Parse(value[2..], CultureInfo.InvariantCulture);
            if (month is < 1 or > 12)
                throw new Failure(1, "month must be in 1..12");
            return new DateOnly(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        }
        return first == last ? $"{Month(first)} (arXiv identifiers {first}.*)"
            : $"{Month(first)} to {Month(last)} (arXiv identifiers {first}.* to {last}.*)";
    }

    private static string OpenIssues(string directory)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<string>();
        foreach (var query in new[] { "Preregister in:title", "preregistration in:title" })
        {
            var list = Command(directory, "gh", "issue", "list", "--state", "open", "--search", query, "--limit", "500",
                "--json", "number,title", "--jq", @".[] | ""#\(.number) \(.title)""");
            using var lines = new StringReader(list);
            while (lines.ReadLine() is { } row)
            {
                var key = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (seen.Add(key))
                    rows.Add(row);
            }
        }
        return rows.Count == 0 ? "(none)" : string.Join('\n', rows);
    }

    private static string CompactRow(string row)
    {
        var split = row.IndexOf(' ');
        if (split < 2 || row[0] != '#' || !row[1..split].All(char.IsAsciiDigit))
            return row;
        var title = row[(split + 1)..];
        var identifiers = new SortedSet<string>(ScalarOrder);
        var offsets = new List<int>();
        var input = new StringBuilder(title.Length);
        var offset = 0;
        foreach (var scalar in title.EnumerateRunes())
        {
            offsets.Add(offset);
            offset += scalar.Utf16SequenceLength;
            input.Append(PatternCharacter(scalar));
        }
        offsets.Add(offset);
        var projected = input.ToString();
        foreach (var pattern in SourceIds)
        {
            foreach (Match match in pattern.Matches(projected))
            {
                var original = title[offsets[match.Index]..offsets[match.Index + match.Length]];
                identifiers.Add(original.TrimEnd(')', ':', '.', ',', ';'));
            }
        }
        var label = identifiers.Count == 0
            ? string.Concat(title.EnumerateRunes().Take(70))
            : string.Join(", ", identifiers);
        return row[..(split + 1)] + label;
    }

    // The issued Rust regexes take one character per Unicode scalar and use Unicode word boundaries.
    private static char PatternCharacter(Rune rune)
    {
        if (rune.IsAscii) return (char)rune.Value;
        if (Rune.IsDigit(rune)) return '0';
        if (Rune.IsWhiteSpace(rune)) return ' ';
        var category = Rune.GetUnicodeCategory(rune);
        bool word = Rune.IsLetter(rune) || rune.Value is 0x200C or 0x200D
            || category is UnicodeCategory.LetterNumber or UnicodeCategory.ConnectorPunctuation
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        return word ? 'ā' : '!';
    }

    private static readonly IComparer<string> ScalarOrder = Comparer<string>.Create((left, right) =>
    {
        var a = left.EnumerateRunes();
        var b = right.EnumerateRunes();
        while (a.MoveNext())
        {
            if (!b.MoveNext()) return 1;
            var difference = a.Current.Value.CompareTo(b.Current.Value);
            if (difference != 0) return difference;
        }
        return b.MoveNext() ? -1 : 0;
    });

    private static string Command(string directory, string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, StandardOutputEncoding = Utf8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        try
        {
            using var child = Process.Start(start) ?? throw new Failure(12, $"could not start {program}");
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEnd();
            var text = stdout.GetAwaiter().GetResult();
            child.WaitForExit();
            if (child.ExitCode != 0)
                throw new Failure(child.ExitCode, stderr.TrimEnd());
            return text;
        }
        catch (Win32Exception e)
        {
            throw new Failure(12, $"{program}: {SystemError(e.NativeErrorCode)}");
        }
    }
}
