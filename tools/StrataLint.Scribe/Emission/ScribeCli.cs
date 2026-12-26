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

        var command = arguments.Count == 0 ? string.Empty : arguments[0];
        try
        {
            if (arguments is ["lean-inputs", "--projection-affected", "--snapshot-from", "-"])
                return ProjectionSnapshotCommand.Run(Console.In, output);
            if (arguments is ["emit-selected"])
                return SelectedEmission.Run(FindRepositoryRoot(workingDirectory), error);
            if (arguments is ["lean-inputs", "--affected", "--paths-from", var manifest, "--base", var revision])
                return PullRequestLeanChecks.Plan(FindRepositoryRoot(workingDirectory), File.ReadAllText(manifest), output, revision);
            if (arguments is ["lean-inputs", "--affected", "--paths-from", var changed])
                return PullRequestLeanChecks.Plan(FindRepositoryRoot(workingDirectory), File.ReadAllText(changed), output);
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
        if (command == "lean-inputs")
        {
            if (arguments.Count != 3 || arguments[1] != "--paths-from"
                || string.IsNullOrWhiteSpace(arguments[2]))
            {
                error.WriteLine("usage: lean-inputs --paths-from <file>");
                return 2;
            }
            try
            {
                foreach (var module in ScribeLeanInputs.Select(FindRepositoryRoot(workingDirectory),
                    RetiredToolsInventory.LeanPaths(File.ReadAllText(arguments[2]))))
                    output.WriteLine(module);
                return 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or FormatException or InvalidOperationException or InvalidDataException)
            {
                error.WriteLine(exception.Message);
                return 2;
            }
        }
        if (command == "resources")
        {
            return ScribeResourceCommands.Run(arguments, workingDirectory,
                () => FindRepositoryRoot(workingDirectory), output, error);
        }

        if (arguments is ["emit", "--paths-from", var sourceFile, "--scoped"]
            && !string.IsNullOrWhiteSpace(sourceFile))
        {
            try
            {
                var repositoryRoot = FindRepositoryRoot(workingDirectory);
                var paths = ReadPaths(sourceFile);
                var scopedInputs = ScribeLeanInputs.Select(repositoryRoot, paths);
                if (paths.IsEmpty)
                {
                    output.WriteLine("emitted: 0 changed blueprint(s)");
                    return 0;
                }
                return ScribeEmitter.EmitPaths(
                    repositoryRoot,
                    paths,
                    check: false,
                    output,
                    error,
                    () => LeanCompiledArtifactReports.ReadScopedRepositoryFiles(repositoryRoot,
                        scopedInputs
                            .Select(static module => module.Replace('.', '/') + ".lean")));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException
                    or FormatException or InvalidOperationException or InvalidDataException)
            {
                error.WriteLine(exception.Message);
                return 2;
            }
        }

        if (arguments is not (["filemap"] or ["filemap", "--check"]))
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            return FileMapEmitter.Emit(FindRepositoryRoot(workingDirectory), arguments.Count == 2, output, error);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }

    private const string Usage =
        "usage: dotnet run --project tools/StrataLint.Scribe -- "
        + "emit-selected | filemap [--check] | lean-inputs [--affected] --paths-from <file> [--base <revision>] | emit --paths-from <file> --scoped "
        + "| content-check --scoped [--report <file>] --targets-from <file> --paths-from <file> "
        + "| resources pack --out <file> | resources verify --pack <file> "
        + "| resources release --out <directory> "
        + "| resources verify-release --dir <directory> [--total-sha256 <digest>]";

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
