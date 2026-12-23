using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class ScopedScribeAdmissionTests
{
    private const string Source = "Blueprint/A.scribe.cs";
    private const string Manifest = "Meta/ReportProducers/managed-analyzer-inputs.json";
    private const string Symbols = "tools/Architecture/BannedSymbols.txt";

    private static RepositorySnapshot Snapshot(string? mode, params string[] paths)
    {
        var raw = RawRepositorySnapshot.Create(paths.Select(path => RawRepositoryEntry.FromText(path, "{}")),
            [new RepositoryPathInventoryEntry(Symbols, mode, "absent", null, null)]);
        return ((SnapshotDecodeOutcome.Decoded)SnapshotDecoder.Decode(raw)).Snapshot;
    }

    private static LeanAxiomReport Report() => LeanAxiomReport.CreateScoped(new Dictionary<string, LeanFileReport>());

    [Fact]
    public void EmptySelectionSkipsSdkAndTempDirectoryUnlessProjectionIsAffected()
    {
        var snapshot = Snapshot(null, Manifest);
        var changes = RawChangeSet.Create([]);
        var selected = ScopedScribeAdmission.Select(".", snapshot, changes, []);
        Assert.Empty(selected.Paths);
        Assert.Empty(selected.Definitions);
        Assert.Same(VerifiedScribeEmissions.Empty, ScopedScribeAdmission.VerifyScoped(
            snapshot, Report(), changes, [], false, () => throw new InvalidOperationException("unexpected directory")));
        var marker = Assert.Throws<InvalidOperationException>(() => ScopedScribeAdmission.VerifyScoped(
            snapshot, Report(), changes, [], true, () => throw new InvalidOperationException("projection directory")));
        Assert.Equal("projection directory", marker.Message);
    }

    [Fact]
    public void InvalidSelectionPrecedesBothDirectoryAndPublishedRules()
    {
        const string missing = "Golden/Projection/missing.json";
        var snapshot = Snapshot(null, Manifest);
        var changes = RawChangeSet.Create([missing]);
        var error = Assert.Throws<InvalidDataException>(() => ScopedScribeAdmission.Select(".", snapshot, changes, [missing]));
        Assert.Equal("projection manifest is missing: " + missing, error.Message);
        var refused = Assert.Throws<InvalidOperationException>(() => ScopedScribeAdmission.VerifyScoped(
            snapshot, Report(), changes, [missing], true, () => throw new InvalidOperationException("unexpected directory")));
        Assert.Equal("SCRIBE_SCOPE_INVALID: " + error.Message, refused.Message);
    }

    [Fact]
    public void MissingIndexedRuleSkipsPublishedMemberAndRestoresOriginalFailure()
    {
        var id = Guid.NewGuid();
        var directory = Path.Combine(Path.GetTempPath(), "stratalint-snapshot-" + id.ToString("N"));
        Assert.False(Directory.Exists(directory));
        var changes = RawChangeSet.Create([Source, "tools/Architecture/BannedSymbols.Guid.txt",
            "tools/Architecture/BannedSymbols.Determinism.txt"]);
        Exception? Check(string? mode)
        {
            var longName = new string('x', 300);
            var snapshot = Snapshot(mode, Source, Manifest, "docs/" + longName, "Meta/Digestion/" + longName);
            var error = Record.Exception(() => ScopedScribeAdmission.VerifyScoped(
                snapshot, Report(), changes, [Source], true, () => id));
            Assert.False(Directory.Exists(directory));
            return error;
        }
        var invalid = Assert.IsType<InvalidDataException>(Check(null));
        Assert.StartsWith("invalid analyzer declaration: " + Manifest, invalid.Message);
        Assert.StartsWith("Projection fixture is missing", Assert.IsType<FileNotFoundException>(Check("100644")).Message);
        Assert.Equal(invalid.Message, Assert.IsType<InvalidDataException>(Check(null)).Message);
    }

    [Fact]
    public void ScannersKeepConstructorOrderAndUtf16Messages()
    {
        const string source = """
            using static A.DefinitionDsl;
            DocumentBlock.Describe.Theorem(); DocumentBlock.Describe.Definition();
            DocumentBlock.Describe.Proposition(); DocumentBlock.Describe.Lemma();
            DefinitionDsl.LeanTheorem(); LeanTheorem(); LeanDeclarationRef.Create();
            Header(); DefinitionDsl.Header(); Header(); DescribeProvenance.Unassessed();
            """;
        Assert.Equal(new[] { 1, 1, 1, 1, 2, 1, 3, 1 }, ScopedScribeAdmission.Count(source));
        Assert.Empty(ScopedScribeAdmission.Scan(source));
        Assert.Equal(new[]
        {
            "CjkSourceCharacter U+20000 '𠀀' (line 1): Blueprint Scribe source must not contain CJK characters",
            "CjkSourceCharacter U+4E2D '中' (line 2): Blueprint Scribe source must not contain CJK characters",
        }, ScopedScribeAdmission.Scan("// 𠀀𠀀\r\n// 中"));
    }
}
