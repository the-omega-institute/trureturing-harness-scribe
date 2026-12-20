using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class ContinuationInputs
{
    internal sealed class InputException(int code, string message) : Exception(message)
    {
        internal int Code { get; } = code;
    }

    internal sealed record Inputs(JsonElement Conclusion, string Previous);
    private static readonly Regex Module = new(@"\A[A-Za-z_][A-Za-z0-9_']*(?:\.[A-Za-z_][A-Za-z0-9_']*)+\z");

    internal static Inputs Load(string directory, string lane, string suffix, string envelope, string tree, string previous)
    {
        foreach (string name in new[] { lane, suffix })
            if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
                throw new InputException(13, "BRIEF_ERROR invalid name: " + name);
        if (!Directory.Exists(Path.GetFullPath(tree, directory)))
            throw new InputException(11, "BRIEF_ERROR worktree missing: " + tree);
        using var doc = JsonDocument.Parse(Read(directory, envelope), new JsonDocumentOptions { MaxDepth = 1000 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("conclusion", out var conclusion) ||
            conclusion.ValueKind != JsonValueKind.Object)
            throw new InputException(13, "BRIEF_ERROR envelope conclusion must be an object");
        return new Inputs(conclusion.Clone(), Read(directory, previous));
    }

    internal static string Read(string directory, string file)
    {
        string path = Path.GetFullPath(file, directory);
        if (!File.Exists(path)) throw new InputException(11, "BRIEF_ERROR missing input: " + file);
        return LaneBrief.Read(path);
    }

    internal static string Targets(string input)
    {
        string[] modules = Regex.Split(input, @"[\s\x1c-\x1f]+").Where(part => part.Length > 0).ToArray();
        if (modules.Length == 0 || !modules.All(module => Module.IsMatch(module)))
            throw new InputException(13, "BRIEF_ERROR NO_TARGETS: dotted Lean module names required");
        return string.Join(' ', modules);
    }

    internal static string Precondition(string tree, string previous) =>
        Path.GetFileName(previous).StartsWith("rework-", StringComparison.Ordinal)
                ? $"Work on the current head of `{tree}`; do not fast-forward, merge or rebase `origin/dev` in this step. Commit fixes on top of that head."
                : $"Preserve the Stage A delivery in `{tree}`: commit any uncommitted delivery as a WIP checkpoint first. Then run `git fetch origin dev && git merge --no-edit origin/dev` (an ordinary merge commit; no rebase, reset, cherry-pick or force push). On a conflict keep this lane's delivered files and dev's version of every other file, and report each resolved path.";
}
