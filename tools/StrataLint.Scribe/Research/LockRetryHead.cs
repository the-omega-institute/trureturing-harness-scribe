using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class LockRetryHead
{
    // Capture across horizontal separators, stopping at the command and Markdown boundaries.
    private const string Token = """[^\s\x1c-\x1f";&|)`]+""";
    private static readonly Regex TargetAssignment = new(
        """(?<![\p{L}\p{N}_])LEAN_TARGETS=(?:"([^"]*)"|'([^']*)'|(""" + Token + @"(?:(?:[^\S\r\n]|[\x1c-\x1f])+" + Token + ")*))");
    private static readonly Regex Module = new(@"\A[A-Za-z_][A-Za-z0-9_']*(?:\.[A-Za-z_][A-Za-z0-9_']*)+\z");

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args is not [var lane, var suffix, var envelope, var tree, var previous, var destination] ||
            args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        try
        {
            int context = ResearchBriefContext.Open(directory, error, out _);
            if (context != 0) return context;
            foreach (string name in new[] { lane, suffix })
                if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
                    return Reject(error, 13, "BRIEF_ERROR invalid name: " + name);
            if (!Directory.Exists(Path.GetFullPath(tree, directory)))
                return Reject(error, 11, "BRIEF_ERROR worktree missing: " + tree);
            string envelopePath = Path.GetFullPath(envelope, directory);
            if (!File.Exists(envelopePath)) return Reject(error, 11, "BRIEF_ERROR missing input: " + envelope);
            using var document = JsonDocument.Parse(LaneBrief.Read(envelopePath), new JsonDocumentOptions { MaxDepth = 1000 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("conclusion", out var conclusion) ||
                conclusion.ValueKind != JsonValueKind.Object)
                return Reject(error, 13, "BRIEF_ERROR envelope conclusion must be an object");
            string previousPath = Path.GetFullPath(previous, directory);
            if (!File.Exists(previousPath)) return Reject(error, 11, "BRIEF_ERROR missing input: " + previous);
            string rest = LaneBrief.Read(previousPath);
            var assignment = Strings(conclusion).Select(text => TargetAssignment.Match(text)).FirstOrDefault(match => match.Success);
            if (assignment == null) return Reject(error, 13, "BRIEF_ERROR NO_TARGETS_IN_ENVELOPE");
            string value = assignment.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value;
            string[] modules = Regex.Split(value, @"[\s\x1c-\x1f]+").Where(part => part.Length > 0).ToArray();
            if (modules.Length == 0 || !modules.All(module => Module.IsMatch(module)))
                return Reject(error, 13, "BRIEF_ERROR NO_TARGETS: dotted Lean module names required");
            string targets = string.Join(' ', modules);
            string precondition = Path.GetFileName(previousPath).StartsWith("rework-", StringComparison.Ordinal)
                ? $"Work on the current head of `{tree}`; do not fast-forward, merge or rebase `origin/dev` in this step. Commit fixes on top of that head."
                : $"Preserve the Stage A delivery in `{tree}`: commit any uncommitted delivery as a WIP checkpoint first. Then run `git fetch origin dev && git merge --no-edit origin/dev` (an ordinary merge commit; no rebase, reset, cherry-pick or force push). On a conflict keep this lane's delivered files and dev's version of every other file, and report each resolved path.";
            string head = Regex.Replace(LaneBrief.Template("Head", "StageARetry"), @"\{\{(\w+)\}\}", token => token.Groups[1].Value switch
            {
                "lane" => lane, "suffix" => suffix, "envelope" => envelope, "targets" => targets, "precondition" => precondition,
                _ => throw new InvalidDataException("unknown retry head field: " + token.Value)
            });
            File.WriteAllText(Path.GetFullPath(destination, directory), head + "\n" + rest);
            output.WriteLine($"HEAD_OK {lane} {suffix} {targets}");
            return 0;
        }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static IEnumerable<string> Strings(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
            yield return element.GetString()!;
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                foreach (var text in Strings(child))
                    yield return text;
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (string key in element.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal))
                foreach (var text in Strings(element.GetProperty(key)))
                    yield return text;
        }
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
