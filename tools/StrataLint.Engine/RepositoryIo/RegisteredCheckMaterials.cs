using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StrataLint.Engine;

// Engine predicates consume the explicit material declaration.
// This projection reads no program, report or inventory fields and invents no inputs.
internal static class RegisteredCheckMaterials
{
    internal const string ManifestPath = "Meta/ci-checks.json";
    private const string ReleaseManifestPath = "tools/ci/ci-checks.json";
    private const string AnalyzerManifestPath = "Meta/ReportProducers/managed-analyzer-inputs.json";
    private static readonly ImmutableDictionary<string, string> AnalyzerMembers =
        ImmutableDictionary.CreateRange(StringComparer.Ordinal, new Dictionary<string, string>
        {
            ["tools/Architecture/BannedSymbols.txt"] = "BannedSymbols.txt",
            ["tools/Architecture/BannedSymbols.Determinism.txt"] = "BannedSymbols.Determinism.txt",
            ["tools/Architecture/BannedSymbols.Guid.txt"] = "BannedSymbols.Guid.txt",
        });
    private sealed record Manifest(string Schema, MaterialDeclaration[] Checks);
    private sealed record MaterialDeclaration(string Id, string[] Materials, string[] MaterialExcludes);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static string PathIn(RepositorySnapshot snapshot) =>
        !snapshot.TryGetFile(ManifestPath, out _) && snapshot.TryGetFile(ReleaseManifestPath, out _)
            ? ReleaseManifestPath : ManifestPath;

    internal static string[] Read(RepositorySnapshot snapshot, string id)
    {
        var path = PathIn(snapshot);
        if (!snapshot.TryGetFile(path, out var file))
            throw new InvalidDataException($"missing check material registration: {path}: {id}");
        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(file.Text, Options);
            if (manifest is null || manifest.Schema != "ci-check-input-registration-v2"
                || manifest.Checks is null || manifest.Checks.Any(check => check is null || string.IsNullOrWhiteSpace(check.Id))
                || manifest.Checks.Select(check => check.Id).Distinct(StringComparer.Ordinal).Count() != manifest.Checks.Length)
                throw new InvalidDataException($"invalid check material registration: {path}: {id}");
            var check = manifest.Checks.SingleOrDefault(check => check.Id == id)
                ?? throw new InvalidDataException($"missing check material registration: {path}: {id}");
            EngineeringProjectRegistry.ValidateMaterials(check.Materials, check.MaterialExcludes, id);
            return EngineeringProjectRegistry.ExpandInputs(snapshot.Files.Keys.Select(path => path.Value),
                check.Materials, check.MaterialExcludes, id);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidDataException)
        {
            throw new InvalidDataException($"invalid check material registration: {path}: {id}: {exception.Message}", exception);
        }
    }

    private static bool IsIndexed(RepositorySnapshot snapshot, string path) =>
        !snapshot.PathInventory.IsDefaultOrEmpty
        && snapshot.PathInventory.Any(entry => entry.IndexMode is not null && entry.Path == path);

    internal static IEnumerable<RepositoryFile> ReadScribeSdkRules(RepositorySnapshot snapshot,
        RawChangeSet changes, string applicationDirectory)
    {
        if (snapshot.TryGetFile(ToolsRelease.PinPath, out _) || IsIndexed(snapshot, ToolsRelease.PinPath)
            || !snapshot.TryGetFile(AnalyzerManifestPath, out var declaration))
            yield break;

        Dictionary<string, string>? hashes = null;
        foreach (var (path, member) in AnalyzerMembers)
        {
            if (snapshot.TryGetFile(path, out _) || IsIndexed(snapshot, path) || changes.ContainsPath(path))
                continue;
            hashes ??= ReadAnalyzerDeclaration(declaration);
            yield return ReadPublishedMember(applicationDirectory, path, $"Scripting/{member}",
                hashes[path], "published analyzer material");
        }
    }

    private static string? ReadSha256(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 64 } hash
        && hash.All(char.IsAsciiHexDigitLower) ? hash : null;

    private static Dictionary<string, string> ReadAnalyzerDeclaration(RepositoryFile declaration)
    {
        try
        {
            using var document = JsonDocument.Parse(declaration.Text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
                    .SequenceEqual(["files", "schema"])
                || root.GetProperty("schema").ValueKind != JsonValueKind.String
                || root.GetProperty("schema").GetString() != "managed-analyzer-inputs-v1"
                || root.GetProperty("files").ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("expected managed-analyzer-inputs-v1 with files");

            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in root.GetProperty("files").EnumerateObject())
            {
                if (!AnalyzerMembers.ContainsKey(property.Name)
                    || ReadSha256(property.Value) is not { } hash
                    || !hashes.TryAdd(property.Name, hash))
                    throw new InvalidDataException($"invalid or duplicate analyzer digest: {property.Name}");
            }
            if (hashes.Count != AnalyzerMembers.Count)
                throw new InvalidDataException("expected all three analyzer digests");
            return hashes;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"invalid analyzer declaration: {AnalyzerManifestPath}: {exception.Message}", exception);
        }
    }

    private static RepositoryFile ReadPublishedMember(string applicationDirectory, string material, string relativePath,
        string hash, string description)
    {
        try
        {
            if (!Path.IsPathFullyQualified(applicationDirectory))
                throw new InvalidDataException("application directory must be absolute");
            var parts = relativePath.Split('/');
            var directory = applicationDirectory;
            foreach (var part in parts.SkipLast(1))
            {
                directory = Path.Combine(directory, part);
                var info = new DirectoryInfo(directory);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("missing, empty or non-regular published member");
            }
            var file = new FileInfo(Path.Combine(directory, parts[^1]));
            // Published inputs are nonempty. Reject zero-length entries before
            // opening them, since Unix special files may have ordinary file attributes.
            if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
                || file.Length == 0)
                throw new InvalidDataException("missing, empty or non-regular published member");
            var bytes = File.ReadAllBytes(file.FullName).ToImmutableArray();
            if (Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan())) != hash)
                throw new InvalidDataException("published member SHA-256 mismatch");
            _ = new UTF8Encoding(false, true).GetCharCount(bytes.AsSpan());
            return new RepositoryFile(RepoPath.CreateKnown(material), bytes, isOpaque: false, gitBlobOid: null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException or InvalidDataException)
        {
            throw new InvalidDataException($"invalid {description}: {material}: {exception.Message}", exception);
        }
    }
}
