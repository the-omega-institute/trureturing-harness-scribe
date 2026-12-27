using System.Collections.Immutable;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class PullRequestLeanChecks
{
    private const string Inspector = "tools/lean-inspector/";
    private const string Interface = "tools/lean-inspector-interface/";

    private static bool IsLeanSource(string path) =>
        LeanClosureValidator.IsReportLean(path)
        || path.EndsWith(".lean", StringComparison.Ordinal)
            && !path.EndsWith("/lakefile.lean", StringComparison.Ordinal)
            && (path.StartsWith("src/", StringComparison.Ordinal)
                || path.StartsWith(Inspector, StringComparison.Ordinal)
                || path.StartsWith(Interface, StringComparison.Ordinal));

    private static RepositorySnapshot Sources(string root)
    {
        var raw = GitRepositorySnapshotReader.ReadCurrent(root, readContents: path => IsLeanSource(path)
            || FrozenStatePath.IsUnderRoot(path) || path is ReportProducerScope.InputManifest or PublishedLeanProject.InspectorModulesManifest,
            pathspecs: ["D5", "Reg", "src", "Trureturing.lean", Inspector, Interface, "Golden/Frozen/state",
                ReportProducerScope.InputManifest, PublishedLeanProject.InspectorModulesManifest, PublishedLeanProject.ProfilePath, ":(glob)Meta/*"]);
        return SnapshotDecoder.Decode(raw) switch
        {
            SnapshotDecodeOutcome.Decoded accepted => accepted.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
    }

    internal static ImmutableArray<RuleFinding> ProofFindings(LeanAxiomReport report) =>
        RepositoryRules.Sorry(report).AddRange(RepositoryRules.Axioms(report));

    internal static int Check(string root, string artifact, ImmutableArray<string> targets,
        ImmutableArray<string> paths, TextWriter output, TextWriter error)
    {
        using var rows = new ScopedReportInput.Rows();
        rows.CheckTargets((uint)targets.Length);
        var snapshot = PublishedLeanProject.ContentDependencySources(Sources(root),
            Environment.GetEnvironmentVariable(PublishedLeanProject.EnvironmentKey));
        var scope = LeanReportScope.Create(snapshot, targets.Select(RepoPath.CreateKnown));
        var report = RawLeanReportArtifact.ReadFileForScope(artifact, scope, validateMaterials: true, bind: rows.Bind);
        var lean = LeanClosureValidator.Validate(scope.SourceSnapshot, report) switch
        {
            LeanValidationOutcome.Accepted accepted => accepted.Capability,
            LeanValidationOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
        var frozen = snapshot.Files.Values.Where(file => FrozenStatePath.TryToModulePath(file.Path.Value, out var owner)
            && scope.Paths.Contains(owner));
        var findings = RepositoryRules.FrozenStates(scope.SourceSnapshot, lean, frozen).AddRange(ProofFindings(report));
        foreach (var finding in findings) error.WriteLine(finding.Path + ": " + finding.Message);
        if (!findings.IsEmpty) return 1;
        var freshness = ScribeEmitter.CheckPaths(root, paths, output, error, report);
        return freshness != 0 ? freshness : ScribeContentChecks.Run(root, paths, report, output, error);
    }
}
