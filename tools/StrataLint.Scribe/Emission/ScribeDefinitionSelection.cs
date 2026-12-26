using System.Collections.Immutable;
using System.Text.Json;

namespace StrataLint.Scribe;

internal sealed record ScribeDefinitionSelection(
    ImmutableArray<string> Paths,
    string? Failure)
{
    internal bool IsSuccess => Failure is null;
}

/// <summary>Maps a changed-path manifest to the definitions whose files must run.</summary>
internal static class ScribeDefinitionSelector
{
    internal static ScribeDefinitionSelection Select(string repositoryRoot, IEnumerable<string> changedPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        var root = Path.GetFullPath(repositoryRoot);
        return Select(
            path => File.Exists(FullPath(root, path)) ? File.ReadAllBytes(FullPath(root, path)) : null,
            changedPaths);
    }

    /// <summary>Selects definitions from repository-relative file contents; <c>null</c> marks an absent file.</summary>
    internal static ScribeDefinitionSelection Select(Func<string, byte[]?> readFile, IEnumerable<string> changedPaths)
    {
        ArgumentNullException.ThrowIfNull(readFile);
        ArgumentNullException.ThrowIfNull(changedPaths);
        try
        {
            var files = new List<(string Path, bool Exists)>();
            foreach (var request in RetiredToolsInventory.DefinitionRequests("changes", changedPaths.ToArray()))
            {
                if (request.Kind == 0) continue;
                var bytes = readFile(request.Path);
                if (request.Kind == 1)
                    files.Add((request.Path, bytes is not null));
                else if (ReadProjection(bytes, request.Path, readFile, files) is { } failure)
                    return new([], failure);
            }
            return new(RetiredToolsInventory.PresentDefinitions(files), null);
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Text.DecoderFallbackException)
        {
            return new([], exception.Message);
        }
    }

    private static string? ReadProjection(byte[]? bytes, string relativePath, Func<string, byte[]?> readFile,
        List<(string Path, bool Exists)> files)
    {
        if (bytes is null) return $"projection manifest is missing: {relativePath}";
        try
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("declarations", out var declarations)
                || declarations.ValueKind != JsonValueKind.Array)
                return $"projection manifest has no declarations array: {relativePath}";
            var sources = declarations.EnumerateArray().Select(static declaration =>
                declaration.ValueKind == JsonValueKind.Object
                && declaration.TryGetProperty("source_path", out var path)
                && path.ValueKind == JsonValueKind.String ? path.GetString() : null).ToArray();
            var records = RetiredToolsInventory.DefinitionRequests("projection",
                sources.Select(source => source ?? "").ToArray());
            for (int i = 0; i < records.Length; ++i)
            {
                if (records[i].Kind == 0)
                    return sources[i] is null ? $"projection record has no source_path: {relativePath}"
                        : $"projection record has invalid source_path: {relativePath}";
                files.Add((records[i].Path, readFile(records[i].Path) is not null));
            }
            return null;
        }
        catch (JsonException exception)
        {
            return $"projection manifest is invalid: {relativePath}: {exception.Message}";
        }
    }

    private static string FullPath(string root, string path) =>
        Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
}
