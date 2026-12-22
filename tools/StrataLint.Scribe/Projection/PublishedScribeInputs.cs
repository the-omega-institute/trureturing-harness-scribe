using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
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
    // Report backfill runs the workflow's installed planner against an older source tree.
    private const string BeforeYamlUpgrade = "9eeabc582e4a03fdcb009b3a9795635b335d1e2c42bfe4c2105b39700a18fcf1";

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
            var historicalLock = source.Path == "tools/StrataLint.Scribe/packages.lock.json"
                && Convert.ToHexStringLower(SHA256.HashData(file.RawBytes.AsSpan())) == BeforeYamlUpgrade;
            var digest = Convert.ToHexStringLower(historicalLock
                ? SHA256.HashData(Encoding.UTF8.GetBytes(HistoricalDocument(assembly, "LockBeforeYamlUpgrade")))
                : SHA256.HashData(content));
            if (!string.Equals(source.Sha256, digest, StringComparison.Ordinal))
                throw new InvalidDataException($"{ManifestPath}: published Scribe source checksum does not match: {source.Path}");
        }
        if (binding.CompiledProjectSourcesSha256 is { } expected)
            sources.UnionWith(VerifyCompiledProjectSources(assembly, expected));
        return sources;
    }

    private static string HistoricalDocument(Assembly assembly, string name)
    {
        var resources = new ResourceManager("StrataLint.Scribe.Resources.HistoricalCompilerDocuments", assembly);
        return resources.GetString(name, System.Globalization.CultureInfo.InvariantCulture)?.ReplaceLineEndings("\n")
            ?? throw new InvalidDataException($"{ManifestPath}: missing historical Scribe compiler documents");
    }

    private static IEnumerable<string> VerifyCompiledProjectSources(Assembly assembly, string expected)
    {
        const string project = "tools/StrataLint.Scribe/";
        var historicalCatalog = expected switch
        {
            "b31252059b6b014e961068f4f8c4aeade5f30b7421be9db27de396622d62187b" => "BeforeEngineeringInventoryRetirement",
            "539805bc9be19ff551e8517d939cd57d470876e9eec43c1a31e1536937a2b45f" => "BeforeProjectionTriggerFix",
            _ => null,
        };
        if (historicalCatalog is not null)
        {
            var records = HistoricalDocument(assembly, historicalCatalog);
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(records.Replace('\t', '\0')));
            if (Convert.ToHexStringLower(digest) != expected)
                throw new InvalidDataException($"{ManifestPath}: historical Scribe compiler document checksum does not match");
            return records.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(row => row[..row.IndexOf('\t')]);
        }
        const string reader = project + "Projection/PublishedScribeInputs.cs";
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
        return CompiledProjectDocuments.Read(metadata, root, project, expected, ManifestPath, "Scribe");
    }
}
