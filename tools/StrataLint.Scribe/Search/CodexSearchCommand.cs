using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static partial class CodexSearchCommand
{
    private const string Renderer = "trureturing-search-brief";
    private const string MathDbBlock = "mathdb-access-block.md";
    private const string Carrier = "You are one independent search seat (nyxid-oracle, ChatGPT Pro).";
    private const string RemoteReading = "Read single files at";
    private const string DeepReading = "Read this repository first.";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeName();

    public static int Run(IReadOnlyList<string> arguments, string workingDirectory, TextWriter output, TextWriter error)
    {
        if (arguments.Count is < 3 or > 5
            || arguments.Skip(1).Any(static value => value.StartsWith("--invalid", StringComparison.Ordinal)))
        {
            return Fail(error, 10, "invalid arguments; see module usage");
        }

        try
        {
            var executable = FindTool(Renderer, workingDirectory);
            if (executable is null)
                return Fail(error, 12, $"missing tool: {Renderer}");

            foreach (var dependency in new[] { "git", "gh" })
            {
                if (FindTool(dependency, workingDirectory) is null)
                    return Fail(error, 12, $"missing tool: {dependency}");
            }

            var scratchInput = Environment.GetEnvironmentVariable("OP_SCRATCH");
            if (string.IsNullOrEmpty(scratchInput))
                return Fail(error, 11, "OP_SCRATCH required");

            var scratch = ResolveDirectory(scratchInput, workingDirectory);
            if (!Directory.Exists(scratch))
                return Fail(error, 11, "scratch directory missing: " + scratch);

            var prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX") ?? string.Empty;
            var letter = arguments[1];
            var round = arguments[2];
            var track = arguments.Count >= 4 ? arguments[3] : "deep";
            if (prefix.Length != 0 && !SafeName().IsMatch(prefix))
                return Fail(error, 13, "invalid name: " + prefix);
            if (!SafeName().IsMatch(letter))
                return Fail(error, 13, "invalid name: " + letter);
            if (!IsPositiveRound(round))
                return Fail(error, 13, "positive round required");
            if (track is not ("deep" or "quick"))
                return Fail(error, 13, "track must be deep or quick");

            var worktree = Require("OP_SEARCH_WORKTREE");
            var outputDirectory = Require("OP_SEARCH_OUTPUT_DIR");
            var exclusions = track == "deep" ? ReadExclusions(Require("OP_CODEX_EXCLUSIONS"), workingDirectory) : "";
            var briefs = Path.Combine(scratch, "briefs");
            var block = ReadMathDbBlock(briefs);
            var name = $"codex-search-{letter}-r{round}";
            var destination = Path.Combine(briefs, name + ".md");
            var staged = Path.Combine(briefs, "." + Path.GetRandomFileName() + ".tmp");

            // Keep the renderer's output off the destination until the Markdown has been validated and written.
            using (new FileStream(staged, FileMode.CreateNew))
            {
            }
            try
            {
                var start = new ProcessStartInfo(executable)
                {
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                start.ArgumentList.Add($"codex-cli:{prefix}{name}");
                start.ArgumentList.Add(staged);
                start.ArgumentList.Add(track);
                if (arguments.Count == 5)
                    start.ArgumentList.Add(arguments[4]);
                var status = Render(start, error);
                if (status != 0)
                {
                    error.WriteLine(FormattableString.Invariant($"BRIEF_IO_ERROR {Renderer} exited with status {status}"));
                    return 16;
                }

                var text = Adapt(ReadText(staged), track, worktree, outputDirectory, exclusions) + block;
                // Open the selected output as the previous renderer did. This preserves its access
                // checks, permissions, symlink target and hard links when the file already exists.
                File.WriteAllText(destination, text, Utf8);
                output.WriteLine(FormattableString.Invariant($"{destination} {text.EnumerateRunes().Count()}"));
                return 0;
            }
            finally
            {
                File.Delete(staged);
            }
        }
        catch (MissingInput exception)
        {
            return Fail(error, 11, exception.Message);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            error.WriteLine("BRIEF_INPUT_MISSING " + exception.Message);
            return 11;
        }
        catch (InvalidDataException exception)
        {
            return Fail(error, 13, exception.Message);
        }
        catch (DecoderFallbackException)
        {
            error.WriteLine("BRIEF_INVALID_INPUT invalid UTF-8");
            return 13;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or Win32Exception or InvalidOperationException or ArgumentException)
        {
            error.WriteLine("BRIEF_IO_ERROR " + exception.Message);
            return 16;
        }
    }

    private static string Adapt(string text, string track, string worktree, string outputDirectory, string exclusions)
    {
        var carrier = text.IndexOf(Carrier, StringComparison.Ordinal);
        if (carrier < 0 || text.IndexOf(Carrier, carrier + Carrier.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidDataException("search carrier anchor missing or ambiguous");

        var start = text.IndexOf(RemoteReading, StringComparison.Ordinal);
        var endAnchor = track == "deep" ? DeepReading : "\n\n";
        var end = start < 0 ? -1 : text.IndexOf(endAnchor, start + RemoteReading.Length, StringComparison.Ordinal);
        if (start < 0 || end < 0)
            throw new InvalidDataException("search repository anchor missing or ambiguous");

        var reading = $"Your worktree `{worktree}` is a detached checkout of `origin/dev`. Read the repository locally, use web search and arXiv for the literature, "
            + "and run `ls Problems/`, `gh issue list --state all --search \"Preregister in:title\" --limit 500` and "
            + "`gh issue list --state all --search \"preregistration in:title\" --limit 500` yourself for the exclusion checks.";
        if (track == "deep")
            reading += " Also skip these candidates, which this session has already assessed (deferred, yielded to another active driver, or famous-hard): "
                + exclusions + "\n\n";

        var introduction = $"You are one independent search seat (codex-cli, thinking stage, read-only). Write nothing outside `{outputDirectory}`; make no commits, pushes or GitHub writes.";
        return text[..start].Replace(Carrier, introduction, StringComparison.Ordinal)
            + reading + text[end..].Replace(Carrier, introduction, StringComparison.Ordinal);
    }

    private static int Render(ProcessStartInfo start, TextWriter error)
    {
        using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {Renderer}.");
        var discard = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        error.Write(child.StandardError.ReadToEnd());
        discard.GetAwaiter().GetResult();
        child.WaitForExit();
        return child.ExitCode;
    }

    private static string? FindTool(string name, string workingDirectory)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (path is null)
            return null;

        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        foreach (var entry in path.Split(Path.PathSeparator))
        {
            var candidate = Path.GetFullPath(Path.Combine(entry, name), workingDirectory);
            if (File.Exists(candidate) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(candidate) & execute) != 0))
                return candidate;
        }

        return null;
    }

    private static string ResolveDirectory(string path, string workingDirectory)
    {
        var absolute = Path.IsPathRooted(path) ? path : Path.Combine(workingDirectory, path);
        var root = Path.GetPathRoot(absolute)!;
        var current = new DirectoryInfo(root);
        foreach (var component in absolute[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (component == "..")
                current = current.Parent ?? current;
            else if (component != ".")
            {
                var next = new DirectoryInfo(Path.Combine(current.FullName, component));
                current = next.Exists && next.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target ? target : next;
            }
        }

        return current.FullName;
    }

    private static bool IsPositiveRound(string round)
    {
        var positive = false;
        foreach (var digit in round.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(digit) != UnicodeCategory.DecimalDigitNumber)
                return false;
            positive |= Rune.GetNumericValue(digit) > 0;
        }

        return positive;
    }

    private static string Require(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value ? value : throw new MissingInput(key + " required");

    private static string ReadExclusions(string path, string workingDirectory)
    {
        var directory = ResolveDirectory(Path.GetDirectoryName(path) ?? ".", workingDirectory);
        var source = Path.Combine(directory, Path.GetFileName(path));
        if (!File.Exists(source))
            throw new MissingInput("missing input: " + path);
        return ReadText(source).TrimEnd('\n');
    }

    private static string ReadMathDbBlock(string briefs)
    {
        var path = Path.Combine(briefs, MathDbBlock);
        if (File.Exists(path))
            return ReadText(path);
        using var resource = typeof(CodexSearchCommand).Assembly.GetManifestResourceStream(MathDbBlock)
            ?? throw new InvalidOperationException("Embedded MathDB block is missing.");
        using var reader = new StreamReader(resource, Utf8, detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }

    private static string ReadText(string path) =>
        Utf8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static int Fail(TextWriter error, int status, string message)
    {
        error.WriteLine("BRIEF_ERROR " + message);
        return status;
    }

    private sealed class MissingInput(string message) : Exception(message);
}
