namespace StrataLint.Scribe;

internal static class ResearchBriefContext
{
    internal static int Open(string directory, TextWriter error, out string scratch,
        string? scratchOverride = null, string? repository = null)
        => Open(directory, error, out scratch, out _, out _, scratchOverride, repository);

    internal static int Open(string directory, TextWriter error, out string scratch, out string main,
        out string remote, string? scratchOverride = null, string? repository = null)
    {
        main = remote = "";
        scratch = scratchOverride ?? Environment.GetEnvironmentVariable("OP_SCRATCH") ?? "";
        if (string.IsNullOrEmpty(scratch)) return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        scratch = Path.GetFullPath(scratch, directory);
        if (!Directory.Exists(scratch)) return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + scratch);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && (!char.IsAsciiLetterOrDigit(prefix[0]) || !StagedPreparation.IsName(prefix)))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);

        repository ??= Environment.GetEnvironmentVariable("SCRIBE_REVIEW_REPOSITORY") ?? directory;
        foreach (string[] check in new[] { new[] { "worktree", "list", "--porcelain" }, new[] { "remote", "get-url", "origin" } })
        {
            var git = ReviewPreparation.ProcessOutput("git", repository, error, check);
            if (git.Code != 0) return Reject(error, 16, "BRIEF_IO_ERROR git " + string.Join(' ', check) + " exited " + git.Code);
            if (check[0] == "worktree")
            {
                main = git.Text.Split('\n', 2)[0].TrimEnd('\r');
                if (main.StartsWith("worktree ", StringComparison.Ordinal)) main = main["worktree ".Length..];
            }
            else remote = git.Text.Trim();
        }
        return 0;
    }

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
