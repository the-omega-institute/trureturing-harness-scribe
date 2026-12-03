using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class PublishedScribeInputs
{
    internal const string ManifestPath = "Meta/ReportProducers/scribe-published-inputs.json";
    private const string MetadataPrefix = "ScribeProducerSource:";

    private sealed record Source(string Path, string Sha256);
    private sealed record Binding(string Schema, Source[] Sources, string? CompiledProjectSourcesSha256 = null);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static IReadOnlySet<string> Read(RepositorySnapshot snapshot)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        if (!snapshot.TryGetFile(ManifestPath, out var file)) return sources;
        Binding? binding;
        try
        {
            binding = JsonSerializer.Deserialize<Binding>(file.Text, Options);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"invalid published Scribe sources in {ManifestPath}: {error.Message}", error);
        }
        if (binding?.Schema != "scribe-published-inputs-v1" || binding.Sources is null
            || (binding.Sources.Length == 0 && binding.CompiledProjectSourcesSha256 is null))
            throw new InvalidDataException($"invalid published Scribe sources in {ManifestPath}");

        var assembly = typeof(PublishedScribeInputs).Assembly;
        var resources = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(attribute => attribute.Key.StartsWith(MetadataPrefix, StringComparison.Ordinal))
            .ToDictionary(attribute => attribute.Key[MetadataPrefix.Length..], attribute => attribute.Value, StringComparer.Ordinal);
        foreach (var source in binding.Sources)
        {
            if (source?.Path is null || !sources.Add(source.Path) || !resources.TryGetValue(source.Path, out var resource)
                || resource is null)
                throw new InvalidDataException($"{ManifestPath}: unknown or duplicate published Scribe source: {source?.Path}");
            using var content = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException($"{ManifestPath}: missing embedded Scribe source: {source.Path}");
            var digest = Convert.ToHexStringLower(SHA256.HashData(content));
            if (!string.Equals(source.Sha256, digest, StringComparison.Ordinal))
                throw new InvalidDataException($"{ManifestPath}: published Scribe source checksum does not match: {source.Path}");
        }
        if (binding.CompiledProjectSourcesSha256 is { } expected)
            sources.UnionWith(VerifyCompiledProjectSources(assembly, expected));
        return sources;
    }

    private static IEnumerable<string> VerifyCompiledProjectSources(Assembly assembly, string expected)
    {
        const string project = "tools/StrataLint.Scribe/";
        const string reader = project + "Projection/PublishedScribeInputs.cs";
        var sha256 = new Guid("8829d00f-11b8-4213-878b-770e8597ac16");
        using var binary = new PEReader(File.OpenRead(assembly.Location));
        var embedded = binary.ReadDebugDirectory().Single(entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
        using var symbols = binary.ReadEmbeddedPortablePdbDebugDirectoryData(embedded);
        var metadata = symbols.GetMetadataReader();
        var documents = metadata.Documents.Select(handle =>
        {
            var document = metadata.GetDocument(handle);
            return (Name: metadata.GetString(document.Name).Replace('\\', '/'), Document: document);
        }).ToArray();
        // The reader's own compiler document locates this project under checkout and SDK path mappings.
        var anchor = documents.Single(item => item.Name == reader || item.Name.EndsWith("/" + reader, StringComparison.Ordinal));
        var root = anchor.Name[..^reader.Length];
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, document) in documents)
        {
            if (!name.StartsWith(root + project, StringComparison.Ordinal) || !name.EndsWith(".cs", StringComparison.Ordinal))
                continue;
            var path = name[root.Length..];
            if (path.Split('/').Any(part => part is "obj" or "bin")) continue;
            if (!RepoPath.TryCreate(path, out _) || metadata.GetGuid(document.HashAlgorithm) != sha256)
                throw new InvalidDataException($"{ManifestPath}: invalid compiled Scribe source: {path}");
            var hash = metadata.GetBlobBytes(document.Hash);
            if (hash.Length != SHA256.HashSizeInBytes || !entries.TryAdd(path, Convert.ToHexStringLower(hash)))
                throw new InvalidDataException($"{ManifestPath}: invalid or duplicate compiled Scribe source: {path}");
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, hash) in entries)
            digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + hash + "\n"));
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != expected)
            throw new InvalidDataException($"{ManifestPath}: compiled Scribe project source checksum does not match");
        return entries.Keys;
    }
}
