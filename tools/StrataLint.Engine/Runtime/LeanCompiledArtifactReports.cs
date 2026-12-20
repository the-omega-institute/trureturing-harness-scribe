using System.Collections.Immutable;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using StrataLint.Runtime;

namespace StrataLint.Engine;

public static class LeanCompiledArtifactReports
{
    public static LeanAxiomReport ReadScopedRepositoryFiles(
        string repositoryRoot, IEnumerable<string> targetPaths, string? reportPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(targetPaths);
        var root = Path.GetFullPath(repositoryRoot);
        var artifactPath = reportPath is null ? ResolveReportPath(root) : Path.GetFullPath(reportPath, root);
        var scope = ReadScopedSources(root, targetPaths.Select(RepoPath.CreateKnown));
        var report = RawLeanReportArtifact.ReadFileForScope(artifactPath, scope, validateMaterials: true);
        return LeanClosureValidator.Validate(scope.SourceSnapshot, report) switch
        {
            LeanValidationOutcome.Accepted => report,
            LeanValidationOutcome.InfrastructureFailure failure => throw new InvalidOperationException(failure.Message),
            _ => throw new InvalidOperationException("Unknown scoped Lean validation outcome."),
        };
    }

    // Inventory and link validation are complete; the source-derived traversal
    // acquires bodies only for the requested utility and import closure.
    private static LeanReportScope ReadScopedSources(string root, IEnumerable<RepoPath> targets)
    {
        if (!File.Exists(Path.Combine(root, ReportProducerScope.InputManifest)))
            return LeanReportScope.Create(ReadSources(root), targets);
        using var inventory = ReportGitInventory.Open(Environment.GetEnvironmentVariable("SCRIBE_GIT_INVENTORY"));
        var raw = GitRepositorySnapshotReader.ReadCurrentProjection(root,
            static path => path == ReportProducerScope.InputManifest, inventory: inventory);
        var snapshot = Decode(WithDeclaredInterface(root, raw, Environment.GetEnvironmentVariable("SCRIBE_LEAN_INTERFACE_INVENTORY")));
        var policyPaths = snapshot.Files.Keys.Where(static path => FileMapDocuments.IsPolicyPath(path.Value))
            .Select(static path => ":(literal)" + path.Value).ToArray();
        return LeanReportScope.Create(snapshot, targets, path =>
        {
            if (snapshot.Files[path].ContentWasRead) return snapshot.Files[path];
            var selected = Decode(GitRepositorySnapshotReader.ReadCurrent(root,
                include: candidate => candidate == path.Value || FileMapDocuments.IsPolicyPath(candidate),
                readContents: candidate => candidate == path.Value,
                pathspecs: [":(literal)" + path.Value, .. policyPaths], inventory: inventory));
            if (!selected.Files.TryGetValue(path, out var source))
                throw new InvalidOperationException("scoped Lean report source is missing: " + path.Value);
            return source;
        });
    }

    private static bool IsInterfaceSource(string path) =>
        path.StartsWith("tools/lean-inspector-interface/", StringComparison.Ordinal)
        && path.EndsWith(".lean", StringComparison.Ordinal);

    internal static RawRepositorySnapshot WithDeclaredInterface(string root, RawRepositorySnapshot raw, string? binary,
        Func<string, IReadOnlyList<string>, (int ExitCode, byte[] StandardOutput, byte[] StandardError)>? execute = null)
    {
        if (string.IsNullOrEmpty(binary) || raw.Entries.Any(entry => entry.Path == ToolsRelease.PinPath)
            || !raw.PathInventory.IsDefault && raw.PathInventory.Any(entry => IsInterfaceSource(entry.Path)))
            return raw;
        if (!Path.IsPathFullyQualified(binary))
            throw new InvalidDataException("Scribe interface inventory requires an absolute executable path");
        try
        {
            (int ExitCode, byte[] StandardOutput, byte[] StandardError) ReadInventory()
            {
                var result = BoundedProcessRunner.Run(binary, ["--ledger-sources", root], root,
                    BoundedProcessRunner.HangDetectionBudget, 16 * 1024 * 1024);
                return (result.ExitCode, result.StandardOutput, result.StandardError);
            }
            var output = execute is null ? ReadInventory() : execute(binary, ["--ledger-sources", root]);
            if (output.ExitCode != 0)
                throw new InvalidDataException("Scribe interface inventory failed: " + Encoding.UTF8.GetString(output.StandardError).TrimEnd());
            using var json = JsonDocument.Parse(output.StandardOutput);
            var sources = new Dictionary<string, RawRepositoryEntry>(StringComparer.Ordinal);
            foreach (var row in json.RootElement.EnumerateArray())
            {
                var path = row.GetProperty("path").GetString();
                if (path is null || !IsInterfaceSource(path) || !RepoPath.TryCreate(path, out _))
                    throw new InvalidDataException("invalid Scribe interface source path: " + path);
                var bytes = row.GetProperty("bytes").EnumerateArray().Select(value => value.GetByte()).ToImmutableArray();
                if (!sources.TryAdd(path, new RawRepositoryEntry(path, bytes)))
                    throw new InvalidDataException("duplicate Scribe interface source: " + path);
            }
            if (sources.Count == 0)
                throw new InvalidDataException("Scribe interface inventory returned no sources");
            return RawRepositorySnapshot.Create(raw.Entries.Concat(sources.Values), raw.PathInventory);
        }
        catch (Exception error) when (error is Win32Exception or JsonException or KeyNotFoundException
            or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("Scribe interface inventory: " + error.Message, error);
        }
    }

    private static RepositorySnapshot Decode(RawRepositorySnapshot raw) =>
        SnapshotDecoder.Decode(raw) switch
        {
            SnapshotDecodeOutcome.Decoded scopedDecoded => scopedDecoded.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure scopedFailure => throw new InvalidOperationException(
                "Repository snapshot for Lean inspection is unavailable: " + scopedFailure.Message),
        };

    private static RepositorySnapshot ReadSources(string root)
    {
        var paths = new[] { "D5", "Reg" }
            .Select(directory => Path.Combine(root, directory))
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.lean", SearchOption.AllDirectories));
        var rootModule = Path.Combine(root, "Trureturing.lean");
        if (File.Exists(rootModule)) paths = paths.Append(rootModule);
        var raw = RawRepositorySnapshot.Create(paths.Select(path => new RawRepositoryEntry(
            Path.GetRelativePath(root, path).Replace('\\', '/'),
            System.Collections.Immutable.ImmutableArray.CreateRange(File.ReadAllBytes(path)))));
        var decoded = SnapshotDecoder.Decode(raw);
        if (decoded is SnapshotDecodeOutcome.InfrastructureFailure failure)
        {
            throw new InvalidOperationException(
                $"Repository snapshot for Lean inspection is unavailable: {failure.Message}");
        }

        return ((SnapshotDecodeOutcome.Decoded)decoded).Snapshot;
    }

    internal static string ResolveReportPath(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        var root = Path.GetFullPath(repositoryRoot);
        var configured = Environment.GetEnvironmentVariable("STRATALINT_LEAN_REPORT");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(root, ".lake/build/stratalint/scoped-lean-report.json")
            : Path.GetFullPath(configured, root);
    }

}
