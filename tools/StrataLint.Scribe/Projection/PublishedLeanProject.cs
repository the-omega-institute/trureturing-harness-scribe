using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class PublishedLeanProject
{
    internal const string ProfilePath = ".config/mise/conf.d/compiled-judge-runtime.toml";
    internal const string AnalyzerManifest = "Meta/ReportProducers/managed-analyzer-inputs.json";
    internal const string InspectorModulesManifest = "Meta/ReportProducers/inspector-planning-sources.json";
    internal const string EnvironmentKey = "TRURETURING_LEAN_MANAGED_RUNTIME";

    private static readonly string[] AnalyzerInputs =
    [
        "tools/Architecture/BannedSymbols.txt",
        "tools/Architecture/BannedSymbols.Determinism.txt",
        "tools/Architecture/BannedSymbols.Guid.txt",
    ];
    private sealed record InspectorBinding(string Schema, string ManifestSha256, string FilesSha256);
    private sealed record AnalyzerBinding(string Schema, Dictionary<string, string> Files);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
    };

    internal static RepositorySnapshot ContentDependencySources(RepositorySnapshot snapshot, string? runtime)
    {
        if (!snapshot.TryGetFile(InspectorModulesManifest, out var registration)) return snapshot;
        if (string.IsNullOrEmpty(runtime) || !snapshot.TryGetFile(ProfilePath, out _))
            throw new InvalidDataException($"{InspectorModulesManifest}: missing installed runtime or {ProfilePath}");
        var binding = JsonSerializer.Deserialize<InspectorBinding>(registration.Text, Options);
        if (binding?.Schema != "inspector-planning-sources-v1")
            throw new InvalidDataException($"{InspectorModulesManifest}: invalid inspector planning registration");
        var manifest = File.ReadAllBytes(Path.Combine(runtime, "inspector-planning-files.txt"));
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != binding.ManifestSha256)
            throw new InvalidDataException($"{InspectorModulesManifest}: planning source manifest checksum does not match");
        var text = Encoding.UTF8.GetString(manifest);
        var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (paths.Length == 0 || text != string.Concat(paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(path => path + "\n")))
            throw new InvalidDataException($"{InspectorModulesManifest}: invalid planning source manifest");
        ReportProducerScope.ValidateInspectorModules(snapshot, paths, "dependency_sources");

        var missing = new List<RawRepositoryEntry>();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in paths)
        {
            var installed = Path.Combine(runtime, path);
            var bytes = File.ReadAllBytes(installed);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (path.EndsWith(".lean", StringComparison.Ordinal) && !snapshot.TryGetFile(path, out _))
                missing.Add(new(path, [.. bytes]));
            if (OperatingSystem.IsWindows()) throw new InvalidDataException($"{InspectorModulesManifest}: unsupported runtime platform");
            var executable = (File.GetUnixFileMode(installed) & UnixFileMode.UserExecute) != 0;
            digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + (executable ? "100755" : "100644") + "\0" + hash + "\n"));
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != binding.FilesSha256)
            throw new InvalidDataException($"{InspectorModulesManifest}: inspector module checksum does not match");
        if (missing.Count == 0) return snapshot;
        return SnapshotDecoder.Decode(RawRepositorySnapshot.Create(missing)) switch
        {
            SnapshotDecodeOutcome.Decoded decoded =>
                RepositorySnapshot.Create(snapshot.Files.AddRange(decoded.Snapshot.Files), snapshot.PathInventory),
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
    }

    private static IReadOnlyDictionary<string, string> AnalyzerDigests(string declaration)
    {
        var binding = JsonSerializer.Deserialize<AnalyzerBinding>(declaration, Options);
        if (binding?.Schema != "managed-analyzer-inputs-v1" || binding.Files?.Count != AnalyzerInputs.Length)
            throw new InvalidDataException($"{AnalyzerManifest}: invalid analyzer input registration");
        foreach (var path in AnalyzerInputs)
            if (!binding.Files.ContainsKey(path))
                throw new InvalidDataException($"{AnalyzerManifest}: missing analyzer registration for {path}");
        return binding.Files;
    }

    internal static string[] ResolveMissingSdkRules(string root, string[] hostPaths, string bundledDirectory)
    {
        var manifest = Path.Combine(root, AnalyzerManifest);
        if (!File.Exists(manifest) || hostPaths.All(File.Exists)) return hostPaths;
        var digests = AnalyzerDigests(File.ReadAllText(manifest));
        return hostPaths.Select(hostPath =>
        {
            if (File.Exists(hostPath)) return hostPath;
            var path = Path.GetRelativePath(root, hostPath).Replace(Path.DirectorySeparatorChar, '/');
            var bundled = Path.Combine(bundledDirectory, Path.GetFileName(hostPath));
            using var file = File.OpenRead(bundled);
            if (!digests.TryGetValue(path, out var expected) || Convert.ToHexStringLower(SHA256.HashData(file)) != expected)
                throw new InvalidDataException($"{AnalyzerManifest}: installed Scribe SDK rule checksum does not match {path}");
            return bundled;
        }).ToArray();
    }
}
