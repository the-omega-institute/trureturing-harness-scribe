using System.Collections.Immutable;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class ScopedScribeInputs
{
    internal static (RepositorySnapshot Snapshot, RawChangeSet Changes) Create(
        IEnumerable<(string Path, byte[]? Body)> files,
        IEnumerable<(string Path, string? Mode)> index,
        string[] changes)
    {
        var entries = files.Select(static file => new RawRepositoryEntry(file.Path,
            file.Body is null ? [] : ImmutableArray.CreateRange(file.Body),
            ContentWasRead: file.Body is not null));

        // This projection supplies only Path and IndexMode to ReadScribeSdkRules.
        // Index membership is independent of both file presence and body selection.
        var inventory = index.Select(static row =>
            new RepositoryPathInventoryEntry(row.Path, row.Mode, string.Empty, null, null)).ToImmutableArray();
        var snapshot = SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries, inventory)) switch
        {
            SnapshotDecodeOutcome.Decoded decoded => decoded.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidOperationException(failure.Message),
        };
        return (snapshot, RawChangeSet.Create(changes));
    }

    internal static (string Path, string[] Roots)[] Select(string root, RepositorySnapshot snapshot,
        RawChangeSet changes, IEnumerable<string> candidates)
    {
        var (paths, definitions) = ScopedScribeAdmission.Select(root, snapshot, changes, candidates);
        return paths.Select(path => (path, definitions[path])).ToArray();
    }

    internal static bool Local(RepositorySnapshot snapshot, RawChangeSet changes) =>
        StatementProjectionReconciliation.IsAffectedBy(snapshot, changes);

    internal static string[] Fixtures(string root) =>
        StatementProjectionFixtureLoader.LoadStatements(root).Keys.Select(LeanImportClosure.ModuleName).ToArray();
}
