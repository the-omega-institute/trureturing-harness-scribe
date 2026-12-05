using System.Collections.Immutable;
using StrataLint.Engine;
using Trureturing.Truth;

namespace StrataLint.Scribe;

internal static class OfflineTruthAssembler
{
    internal static string Assemble(string repositoryRoot, string revision, string sourceTree,
        string candidateLeanReport, string scribePackPath, string scribePackDigest,
        string outputDirectory, string dagPath, string sourceRepository, TruthReleaseProducer producer,
        TruthReleaseTrust trust, string producedAt, string? nativeExporter)
    {
        var suppliedDefinitions = ScribePackInput.ReadDefinitions(scribePackPath, scribePackDigest);
        TruthExportValidation.RequireGitObjectId(producer.PackageCommit, "producer_package_commit");
        var contentHashes = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var snapshot = Decode(GitRepositorySnapshotReader.ReadTrackedRevisionProjection(
            repositoryRoot, revision, IsReleaseInput, (path, hash) => contentHashes.Add(path, hash)));
        var report = RawLeanReportArtifact.ReadFile(candidateLeanReport, snapshot,
            out var rawLeanReportBytes, validateMaterials: false);
        var lean = LeanClosureValidator.Validate(snapshot, report) switch
        {
            LeanValidationOutcome.Accepted accepted => accepted.Capability,
            LeanValidationOutcome.InfrastructureFailure failure => throw new InvalidOperationException(failure.Message),
        };
        var truth = new TruthContext(snapshot, lean, report);
        var states = LeanTruthStates.Resolve(snapshot, truth.Lean);
        var projection = TruthDagProjectionAssembler.Build(truth.Snapshot, truth.Lean, states);
        ImmutableArray<byte> truthExportBytes;
        TruthExportModel truthExport;
        if (nativeExporter is { } exporter)
        {
            FrozenContentAddress.ValidateStateEvidence(truth.Snapshot, truth.Lean, states);
            truthExportBytes = NativeTruthExport.Generate(exporter, snapshot, projection,
                rawLeanReportBytes, revision, sourceTree);
            truthExport = TruthExportJsonReader.Read(truthExportBytes.AsSpan());
        }
        else
        {
            truthExport = ProjectClosedTruth(truth, states, revision, sourceTree);
            truthExportBytes = TruthExportJsonWriter.Write(truthExport);
        }
        var truthGraph = AssembleTruthGraph(
            contentHashes, truth, projection, rawLeanReportBytes, suppliedDefinitions, out _);
        truthGraph = TruthGraphModelBuilder.WithDeclarationMarkers(truthGraph, truthExport);
        var truthGraphBytes = TruthGraphJsonWriter.Write(truthGraph);
        var dagMarkdownBytes = CanonicalDagWriter.Write(projection, truthGraph.Truth);
        var blueprintIndexBytes = BlueprintIndexAssembler.Assemble(snapshot);
        var sourceSnapshot = SourceSnapshotAssembler.Assemble(
            snapshot,
            revision,
            sourceTree,
            sourceRepository,
            producer.PackageCommit,
            truthGraphBytes,
            rawLeanReportBytes,
            dagMarkdownBytes,
            truthExportBytes);
        var digest = TruthReleaseBundleWriter.WriteBundle(
            outputDirectory,
            new TruthReleaseBundleInput(
                sourceSnapshot,
                truthGraphBytes,
                rawLeanReportBytes,
                truthExportBytes,
                blueprintIndexBytes,
                new TruthReleaseSource(sourceRepository, revision, sourceTree),
                trust,
                producer,
                producedAt)
            {
                ManifestSchema = TruthReleaseManifestReader.ScheduledSchema,
            });
        using var dagOutput = new FileStream(dagPath, FileMode.CreateNew, FileAccess.Write);
        dagOutput.Write(dagMarkdownBytes.AsSpan());
        return digest;
    }

    private static TruthExportModel ProjectClosedTruth(TruthContext truth, ImmutableDictionary<RepoPath, TruthState> states,
        string revision, string sourceTree)
    {
        var frozen = FrozenStateCatalog.Load(truth.Snapshot);
        var adjacency = LeanImportAdjacency.BuildFromSources(truth.Snapshot);
        FrozenContentAddress.ValidateStateEvidence(truth.Snapshot, truth.Lean, states);
        var nodes = ImmutableArray.CreateBuilder<TruthExportNode>();
        FrozenContentAddress.VisitClosed(truth.Lean, states, adjacency, null, material =>
        {
            var record = frozen.Records.GetValueOrDefault(material.RepoPath);
            nodes.Add(TruthExportProjection.ProjectNode(material, record is not null, record, truth.Report));
        });
        return TruthExportModel.Create(nodes.ToImmutable(), revision, sourceTree);
    }

    private static TruthGraphExportModel AssembleTruthGraph(
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> contentHashes,
        TruthContext truth,
        TruthDagProjection projection,
        ImmutableArray<byte> rawLeanReportBytes,
        IReadOnlyList<DocumentDefinition> suppliedDefinitions, out int unresolvedReferences)
    {
        var provenance = new TruthGraphProvenance(
            SnapshotContentDigest.ComputeContentHashes(
                contentHashes,
                suppliedDefinitions.Select(static definition => definition.RelativePath.Value)),
            RawLeanReportArtifact.ContentAddress(rawLeanReportBytes.AsSpan()));
        return TruthGraphModelBuilder.Create(
            projection,
            provenance,
            suppliedDefinitions,
            DeclarationCatalog.Create(truth.Report),
            out unresolvedReferences);
    }

    internal static bool IsReleaseInput(string path) =>
        !path.StartsWith("Meta/Digestion/", StringComparison.Ordinal)
        && !path.StartsWith("docs/", StringComparison.Ordinal);

    private static RepositorySnapshot Decode(RawRepositorySnapshot raw) =>
        SnapshotDecoder.Decode(raw) switch
        {
            SnapshotDecodeOutcome.Decoded decoded => decoded.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidOperationException(
                "immutable revision snapshot is invalid: " + failure.Message),
        };

    private sealed record TruthContext(RepositorySnapshot Snapshot, AcceptedLeanClosure Lean, LeanAxiomReport Report);
}
