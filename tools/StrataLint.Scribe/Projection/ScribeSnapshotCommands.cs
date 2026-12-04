using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class ScribeSnapshotCommands
{
    private sealed record ProjectionRequest(Dictionary<string, byte[]?> Files, string[] Changes);

    private sealed record DependencyRequest(Dictionary<string, byte[]?> Files);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static int WriteProjectionAffected(TextReader input, TextWriter output)
    {
        var request = Read<ProjectionRequest>(input, "projection");
        if (request?.Files is null || request.Changes is null)
            throw new InvalidDataException("The projection snapshot requires files and changes.");

        var entries = request.Files.Select(file =>
        {
            // These are the only documents whose contents the producer registration reads.
            // All other entries still participate in glob, project and change selection.
            if (file.Value is null && (file.Key == ReportProducerScope.InputManifest
                || file.Key == ReportProducerScope.EngineeringManifest
                || file.Key.StartsWith("Meta/ReportProducers/", StringComparison.Ordinal)))
                throw new InvalidDataException("Missing projection snapshot contents: " + file.Key);
            return new RawRepositoryEntry(file.Key, file.Value is null ? [] : [.. file.Value], ContentWasRead: file.Value is not null);
        });
        var snapshot = Decode(entries);
        var changes = RawChangeSet.Create(request.Changes);
        var lean = PublishedLeanProject.Read(snapshot, Environment.GetEnvironmentVariable(PublishedLeanProject.EnvironmentKey));
        var affected = StatementProjectionReconciliation.IsAffectedBy(snapshot, changes, lean);
        output.WriteLine(affected ? "true" : "false");
        return 0;
    }

    internal static int WriteContentDependencies(TextReader input, TextWriter output)
    {
        var request = Read<DependencyRequest>(input, "dependency");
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

    private static T? Read<T>(TextReader input, string subject)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(input.ReadToEnd(), Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Invalid {subject} snapshot: {exception.Message}", exception);
        }
    }

    private static RepositorySnapshot Decode(IEnumerable<RawRepositoryEntry> entries) =>
        SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries)) switch
        {
            SnapshotDecodeOutcome.Decoded decoded => decoded.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
}
