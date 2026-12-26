using System.Collections.Immutable;
using StrataLint.Engine;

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
            if (arguments is ["lean-inputs", "--projection-affected", "--snapshot-from", "-"])
                return ProjectionSnapshotCommand.Run(Console.In, output);
            if (arguments is ["lean-inputs", "--affected", "--paths-from", var manifest, "--base", var revision])
                return PullRequestLeanChecks.Plan(FindRepositoryRoot(workingDirectory), File.ReadAllText(manifest), output, revision);
            if (arguments is ["lean-inputs", "--affected", "--paths-from", var changed])
                return PullRequestLeanChecks.Plan(FindRepositoryRoot(workingDirectory), File.ReadAllText(changed), output);
            if (arguments is ["lean-inputs", "--paths-from", var file] && !string.IsNullOrWhiteSpace(file))
            {
                foreach (var module in ScribeLeanInputs.Select(FindRepositoryRoot(workingDirectory),
                    RetiredToolsInventory.LeanPaths(File.ReadAllText(file))))
                    output.WriteLine(module);
                return 0;
            }
            if (arguments is ["content-check", "--scoped", "--report", var artifact, "--targets-from", var targets,
                "--paths-from", var changedPaths] && !string.IsNullOrWhiteSpace(artifact)
                && !string.IsNullOrWhiteSpace(targets) && !string.IsNullOrWhiteSpace(changedPaths))
                return PullRequestLeanChecks.Check(FindRepositoryRoot(workingDirectory), artifact,
                    ReadPaths(targets), ReadPaths(changedPaths), output, error);
            if (arguments is ["content-check", "--scoped", "--targets-from", var emptyTargets,
                "--paths-from", var paths] && !string.IsNullOrWhiteSpace(emptyTargets) && !string.IsNullOrWhiteSpace(paths))
                return PullRequestLeanChecks.Check(FindRepositoryRoot(workingDirectory), null,
                    ReadPaths(emptyTargets), ReadPaths(paths), output, error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or FormatException or InvalidOperationException or InvalidDataException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }

        error.WriteLine(Usage);
        return 2;
    }

    private const string Usage =
        "usage: dotnet run --project tools/StrataLint.Scribe -- "
        + "lean-inputs --paths-from <file> | lean-inputs --affected --paths-from <file> [--base <revision>] "
        + "| lean-inputs --projection-affected --snapshot-from - "
        + "| content-check --scoped [--report <file>] --targets-from <file> --paths-from <file>";

    private static ImmutableArray<string> ReadPaths(string path) =>
        MarkdownFormulaScope.ParsePaths(File.ReadAllText(path));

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
