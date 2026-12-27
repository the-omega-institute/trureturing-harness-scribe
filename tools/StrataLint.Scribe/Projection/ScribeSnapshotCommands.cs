using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class ScribeSnapshotCommands
{
    private sealed record DependencyRequest(Dictionary<string, byte[]?> Files);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static int WriteContentDependencies(TextReader input, TextWriter output)
    {
        var request = Read(input);
        string[] required = [ReportProducerScope.InputManifest, PublishedLeanProject.InspectorModulesManifest, PublishedLeanProject.ProfilePath];
        if (request?.Files is null || request.Files.Count != required.Length)
            throw new InvalidDataException("The dependency snapshot requires the report inputs, Inspector registration and runtime profile.");
        var entries = required.Select(path => request.Files.TryGetValue(path, out var bytes) && bytes is not null
            ? new RawRepositoryEntry(path, [.. bytes])
            : throw new InvalidDataException("Missing dependency snapshot contents: " + path));
        var snapshot = Decode(entries);
        var effective = PublishedLeanProject.ContentDependencySources(snapshot,
            Environment.GetEnvironmentVariable(PublishedLeanProject.EnvironmentKey));
        var sources = effective.Files.Values.Where(file => !snapshot.Files.ContainsKey(file.Path))
            .OrderBy(file => file.Path.Value, StringComparer.Ordinal)
            .ToDictionary(file => file.Path.Value, file => file.RawBytes.ToArray(), StringComparer.Ordinal);
        output.WriteLine(JsonSerializer.Serialize(sources));
        return 0;
    }

    private static DependencyRequest? Read(TextReader input)
    {
        try
        {
            return JsonSerializer.Deserialize<DependencyRequest>(input.ReadToEnd(), Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Invalid dependency snapshot: {exception.Message}", exception);
        }
    }

    private static RepositorySnapshot Decode(IEnumerable<RawRepositoryEntry> entries) =>
        SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries)) switch
        {
            SnapshotDecodeOutcome.Decoded decoded => decoded.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
}
