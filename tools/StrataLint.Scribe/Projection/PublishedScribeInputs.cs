using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class PublishedScribeInputs
{
    internal const string ManifestPath = "Meta/ReportProducers/scribe-published-inputs.json";
    private const string MetadataPrefix = "ScribeProducerSource:";

    private sealed record Source(string Path, string Sha256);
    private sealed record Binding(string Schema, Source[] Sources);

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
        if (binding?.Schema != "scribe-published-inputs-v1" || binding.Sources is not { Length: > 0 })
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
        return sources;
    }
}
