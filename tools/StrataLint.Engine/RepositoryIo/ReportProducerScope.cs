using System.Text.Json;
using System.Text.Json.Serialization;

namespace StrataLint.Engine;

internal static class ReportProducerScope
{
    internal const string InputManifest = "lean-report-inputs.json";
    private sealed record Include(string Pattern, bool Optional);
    private sealed record PathSet(Include[] Include, string[] Exclude);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static void ValidateInspectorModules(RepositorySnapshot snapshot, string[] paths, string scopeName = "inspector_sources")
    {
        const string inspector = "tools/lean-inspector/**/*.lean";
        const string inspectorInterface = "tools/lean-inspector-interface/**/*.lean";
        if (!NativeManifest(snapshot).TryGetProperty(scopeName, out var scope))
            throw new InvalidDataException($"{InputManifest}: missing {scopeName}");
        var set = scope.Deserialize<PathSet>(Options);
        if (set?.Include is null || set.Exclude is null || set.Include.Any(include => include is null))
            throw new InvalidDataException($"{InputManifest}: invalid inspector source scope");
        foreach (var (pattern, optional) in new[] { (inspector, true), (inspectorInterface, false) })
            if (set.Include.Where(include => include.Pattern == pattern).ToArray() is not [var entry] || entry.Optional != optional)
                throw new InvalidDataException($"{InputManifest}: published inspector modules require their original scope: {pattern}");
        var included = new[] { inspector, inspectorInterface }.Select(FileMapGlob.Create).ToArray();
        var excluded = set.Exclude.Select(FileMapGlob.Create).ToArray();
        if (!set.Exclude.Contains("**/.lake/**", StringComparer.Ordinal)
            || paths.Any(path => !RepoPath.TryCreate(path, out _) || !included.Any(glob => glob.IsMatch(path))
                || excluded.Any(glob => glob.IsMatch(path))))
            throw new InvalidDataException($"{InputManifest}: installed inspector module differs from its source scope");
    }

    private static JsonElement NativeManifest(RepositorySnapshot snapshot) =>
        JsonSerializer.Deserialize<JsonElement>(snapshot.Files[RepoPath.CreateKnown(InputManifest)].Text, Options);
}
