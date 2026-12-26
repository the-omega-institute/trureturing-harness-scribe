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
        + "| lean-inputs --projection-affected --snapshot-from -";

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
