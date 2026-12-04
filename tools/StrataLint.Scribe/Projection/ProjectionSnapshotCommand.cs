using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class ProjectionSnapshotCommand
{
    private sealed record Request(Dictionary<string, byte[]?> Files, string[] Changes);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static int Run(TextReader input, TextWriter output)
    {
        Request? request;
        try
        {
            request = JsonSerializer.Deserialize<Request>(input.ReadToEnd(), Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid projection snapshot: " + exception.Message, exception);
        }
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
        var snapshot = SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries)) switch
        {
            SnapshotDecodeOutcome.Decoded decoded => decoded.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
        var changes = RawChangeSet.Create(request.Changes);
        var lean = PublishedLeanProject.Read(snapshot, Environment.GetEnvironmentVariable(PublishedLeanProject.EnvironmentKey));
        var affected = StatementProjectionReconciliation.IsAffectedBy(snapshot, changes, lean);
        output.WriteLine(affected ? "true" : "false");
        return 0;
    }
}
