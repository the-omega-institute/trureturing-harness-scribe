using System.Collections.Immutable;

namespace StrataLint.Scribe;

public static class ScribeCli
{
    public static int Run(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TextWriter output,
        TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        try
        {
            if (arguments is ["content-check", "--dependency-sources", "--snapshot-from", "-"])
                return ScribeSnapshotCommands.WriteContentDependencies(Console.In, output);
            if (arguments is ["content-check", "--scoped", "--report", var artifact, "--targets-from", var targets,
                "--paths-from", var changedPaths] && !string.IsNullOrWhiteSpace(artifact)
                && !string.IsNullOrWhiteSpace(targets) && !string.IsNullOrWhiteSpace(changedPaths))
                return PullRequestLeanChecks.Check(FindRepositoryRoot(workingDirectory), artifact,
                    ReadPaths(targets), ReadPaths(changedPaths), output, error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or FormatException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }

        error.WriteLine("usage: content-check --dependency-sources --snapshot-from - "
            + "| content-check --scoped --report <file> --targets-from <file> --paths-from <file>");
        return 2;
    }

    private static ImmutableArray<string> ReadPaths(string pathsFile) =>
        MarkdownFormulaScope.ParsePaths(File.ReadAllText(pathsFile));

    private static string FindRepositoryRoot(string workingDirectory)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(workingDirectory));
             current is not null;
             current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "global.json"))
                && Directory.Exists(Path.Combine(current.FullName, "Blueprint")))
            {
                return current.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate a repository root containing global.json and Blueprint/.");
    }
}
