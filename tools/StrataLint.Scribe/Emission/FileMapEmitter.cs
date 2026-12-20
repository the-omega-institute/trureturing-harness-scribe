using StrataLint.Engine;
using System.Text.Json;

namespace StrataLint.Scribe;

internal static class FileMapEmitter
{

    internal static int WriteGeneratedArtifacts(string root, TextWriter output)
    {
        var manifest = FileMapLoader.LoadRepository(root);
        var snapshot = GitRepositorySnapshotReader.ReadCurrent(root, readContents: static _ => false,
            pathspecs: ["Blueprint", FileMapLoader.RelativePath, ":(glob)Meta/FILEMAP.*.toml"], includeToolsRelease: false);
        var documents = snapshot.PathInventory
            .Where(static entry => entry.EffectiveMode is not null)
            .Select(static entry => entry.Path)
            .Where(path => path.StartsWith("Blueprint/", StringComparison.Ordinal)
                && path.EndsWith(".scribe.cs", StringComparison.Ordinal)
                && manifest.Match(path).Any(static entry => entry.Kind == FileMapKind.Data))
            .Select(static path => path[..^".scribe.cs".Length] + ".md");
        var artifacts = GeneratedArtifactInventory.Create(documents)
            .Select(static artifact => new { path = artifact.Path, producer = artifact.Producer, artifact_id = artifact.ArtifactId });
        output.WriteLine(JsonSerializer.Serialize(artifacts));
        return 0;
    }

    internal static int Emit(
        string repositoryRoot,
        bool check,
        TextWriter output,
        TextWriter error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        try
        {
            var manifest = FileMapLoader.LoadRepository(repositoryRoot);
            var first = FileMapProjectionWriter.Write(manifest);
            var second = FileMapProjectionWriter.Write(manifest);
            if (!first.AsSpan().SequenceEqual(second.AsSpan()))
            {
                throw new InvalidOperationException("FILEMAP projection writer is not byte deterministic.");
            }

            var path = Path.Combine(repositoryRoot, GeneratedArtifactInventory.FileMap.Path);
            var current = File.Exists(path) ? File.ReadAllBytes(path) : [];
            if (current.AsSpan().SequenceEqual(first.AsSpan()))
            {
                output.WriteLine("checked: " + GeneratedArtifactInventory.FileMap.Path);
                return 0;
            }

            if (check)
            {
                error.WriteLine("out of date: " + GeneratedArtifactInventory.FileMap.Path);
                return 1;
            }

            var parent = Path.GetDirectoryName(path)
                ?? throw new InvalidOperationException("FILEMAP projection path has no parent directory.");
            Directory.CreateDirectory(parent);
            File.WriteAllBytes(path, first.AsSpan());
            output.WriteLine("wrote: " + GeneratedArtifactInventory.FileMap.Path);
            return 0;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException
                or FormatException)
        {
            error.WriteLine("filemap emit failed: " + exception.Message);
            return 2;
        }
    }
}
