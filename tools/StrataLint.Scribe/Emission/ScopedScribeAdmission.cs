using System.Collections.Immutable;
using System.Globalization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal sealed class ScribeVerificationException(int exitCode, string message) : InvalidOperationException(message)
{
    internal int ExitCode { get; } = exitCode;
}

internal static class ScopedScribeAdmission
{
    // Planning selects from the snapshot, then runs the selected files on disk.
    internal static (ImmutableArray<string> Paths, ImmutableDictionary<string, string[]> Definitions) Select(
        string root, RepositorySnapshot snapshot, RawChangeSet changes, IEnumerable<string> scribePaths)
    {
        var selection = SelectDefinitions(snapshot, scribePaths);
        if (!selection.IsSuccess) throw new InvalidDataException(selection.Failure);
        var definitions = selection.Paths.IsEmpty ? ImmutableDictionary<string, string[]>.Empty
            : ScribeLeanInputs.ByDefinition(root, selection,
                RegisteredCheckMaterials.ReadScribeSdkRules(snapshot, changes, AppContext.BaseDirectory));
        return (selection.Paths, definitions);
    }

    private static ScribeDefinitionSelection SelectDefinitions(RepositorySnapshot snapshot, IEnumerable<string> paths) =>
        ScribeDefinitionSelector.Select(
            path => snapshot.TryGetFile(path, out var file) ? file.RawBytes.ToArray() : null, paths);

    internal static VerifiedScribeEmissions VerifyScoped(RepositorySnapshot snapshot, LeanAxiomReport report,
        RawChangeSet changes, IReadOnlyList<string> selectedPaths, bool projectionAffected, Func<Guid> nextSnapshotId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(report);
        if (changes is null || selectedPaths is null)
            throw new InvalidOperationException("SCRIBE_SCOPE_REQUIRED: supply an explicit definition scope.");
        var selection = SelectDefinitions(snapshot, selectedPaths);
        if (!selection.IsSuccess)
            throw new InvalidOperationException("SCRIBE_SCOPE_INVALID: " + selection.Failure);
        if (!projectionAffected && selection.Paths.IsEmpty)
            return VerifiedScribeEmissions.Empty;

        // The host supplies a fresh identifier only after the scope check. Selection
        // ran against the working directory. Verification must use the original bytes.
        var root = Path.Combine(Path.GetTempPath(), "stratalint-snapshot-" + nextSnapshotId().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Enumerate published rules with the original files before writing any member.
            IEnumerable<RepositoryFile> rules = selection.Paths.IsEmpty ? []
                : RegisteredCheckMaterials.ReadScribeSdkRules(snapshot, changes, AppContext.BaseDirectory);
            foreach (var file in snapshot.Files.Values.Concat(rules)
                .Where(static file => !file.Path.Value.StartsWith("Meta/Digestion/", StringComparison.Ordinal)
                    && !file.Path.Value.StartsWith("docs/", StringComparison.Ordinal))
                .OrderBy(static file => file.Path.Value, StringComparer.Ordinal))
            {
                var destination = Path.Combine(root, file.Path.Value.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)
                    ?? throw new InvalidOperationException("snapshot path has no parent directory"));
                File.WriteAllBytes(destination, file.RawBytes.AsSpan());
            }

            if (projectionAffected)
                StatementProjectionReconciliation.Verify(root, DeclarationCatalog.Create(report));
            return VerifyMaterialized(root, report, selection.Paths);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static VerifiedScribeEmissions VerifyMaterialized(string root, LeanAxiomReport report,
        ImmutableArray<string> paths)
    {
        var admission = ScribeSdkAdmission.Check(root, paths);
        if (admission.ExitCode != 0)
        {
            var error = new StringWriter(CultureInfo.InvariantCulture);
            admission.WriteFailure(error);
            throw new ScribeVerificationException(admission.ExitCode, error.ToString());
        }
        var results = ScribeScriptHost.ExecuteBatch(root, paths);
        var failures = results.Where(result => !result.IsSuccess).ToArray();
        if (failures.Length != 0)
            throw new ScribeVerificationException(
                failures.Any(result => result.Failure?.Code is ScribeScriptFailureCode.HostConfiguration
                    or ScribeScriptFailureCode.SourceRead or ScribeScriptFailureCode.TypeLoad) ? 2 : 1,
                "Scribe emission verification failed: "
                + string.Join("; ", failures.Select(result => result.Failure)));

        var selected = results.Select(result => ScribeResourceCodec.Decode(
            ScribeResourceCodec.Encode(result.Definition!), result.Definition!.Document.Header.Gid.Value,
            result.RelativePath)).ToArray();
        if (selected.Length == 0) return VerifiedScribeEmissions.Empty;
        var diagnostics = new StringWriter(CultureInfo.InvariantCulture);
        return ScribeEmitter.Verify(root, diagnostics, report, selected, scoped: true)
            ?? throw new ScribeVerificationException(1, "Scribe emission verification failed: " + diagnostics.ToString().Trim());
    }

    internal static int[] Count(string source)
    {
        var counts = ScribeLegacyConstructorScanner.Count(source);
        return Enum.GetValues<ScribeLegacyConstructor>().Select(kind => counts[kind]).ToArray();
    }

    internal static string[] Scan(string source) =>
        ScribeNarrativeScanner.Scan(source).Select(finding => finding.Message).ToArray();
}
