using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class ScopedScribeInputsTests
{
    private const string Manifest = "Meta/ReportProducers/managed-analyzer-inputs.json";
    private const string Symbols = "tools/Architecture/BannedSymbols.txt";
    private const string Projection = "Golden/Projection/item.json";

    [Fact]
    public void SnapshotOwnsBytesAndDistinguishesUnreadFromEmpty()
    {
        byte[] body = [0x61, 0x0d, 0x0a];
        var (snapshot, changes) = ScopedScribeInputs.Create(
            [("read", body), ("empty", []), ("unread", null), ("docs/develop/theory/raw", [0xff])],
            [("removed", "100644"), ("read", null)], ["removed", "read"]);
        body[0] = 0xff;
        Assert.True(snapshot.TryGetFile("read", out var read));
        Assert.Equal("a\r\n", read.Text);
        Assert.Null(read.GitBlobOid);
        Assert.True(snapshot.TryGetFile("empty", out var empty));
        Assert.True(snapshot.TryGetFile("unread", out var unread));
        Assert.True(empty.ContentWasRead);
        Assert.False(unread.ContentWasRead);
        Assert.True(empty.RawBytes.IsEmpty);
        Assert.True(unread.RawBytes.IsEmpty);
        Assert.True(snapshot.TryGetFile("docs/develop/theory/raw", out var opaque));
        Assert.True(opaque.IsOpaque);
        Assert.Equal((byte)0xff, Assert.Single(opaque.RawBytes));
        Assert.False(snapshot.TryGetFile("removed", out _));
        Assert.Equal(new[] { "removed", "read" }, changes.Paths.Select(path => path.Value));
    }

    [Fact]
    public void DecodeKeepsEntryOrderAndPrecedesChangeValidation()
    {
        var utf8 = Assert.Throws<InvalidOperationException>(() =>
            ScopedScribeInputs.Create([("z", [0xff]), ("a", null), ("A", null)], [], ["../x"]));
        Assert.Equal("Repository file must be strict UTF-8: z.", utf8.Message);
        var collision = Assert.Throws<InvalidOperationException>(() =>
            ScopedScribeInputs.Create([("a", null), ("A", [0xff])], [], ["../x"]));
        Assert.Equal("Repository path is duplicated or case-colliding: A.", collision.Message);
        var changed = Assert.Throws<ArgumentException>(() => ScopedScribeInputs.Create([], [], ["a", "A"]));
        Assert.Equal("entries", changed.ParamName);
        Assert.StartsWith("Duplicate or case-colliding changed path: A", changed.Message);
    }

    [Fact]
    public void IndexMembershipIsExactAndIndependentOfFiles()
    {
        static RepositoryFile[] Rules(string path, string? mode)
        {
            var (snapshot, changes) = ScopedScribeInputs.Create([(Manifest, "{}"u8.ToArray())], [(path, mode)],
                ["tools/Architecture/BannedSymbols.Guid.txt", "tools/Architecture/BannedSymbols.Determinism.txt"]);
            return RegisteredCheckMaterials.ReadScribeSdkRules(snapshot, changes, AppContext.BaseDirectory).ToArray();
        }
        var first = Assert.Throws<InvalidDataException>(() => Rules(Symbols, null));
        Assert.StartsWith("invalid analyzer declaration: " + Manifest, first.Message);
        Assert.Empty(Rules(Symbols, "100755"));
        Assert.Empty(Rules(Symbols, string.Empty));
        Assert.Empty(Rules("Meta/tools-release.json", "100644"));
        Assert.Equal(first.Message, Assert.Throws<InvalidDataException>(() => Rules(Symbols.ToUpperInvariant(), "100644")).Message);
        Assert.Equal(first.Message, Assert.Throws<InvalidDataException>(() => Rules(Symbols, null)).Message);
    }

    [Fact]
    public void CandidateSelectionIsIndependentOfLocalProjection()
    {
        var (snapshot, changes) = ScopedScribeInputs.Create([], [], [Projection]);
        Assert.Empty(ScopedScribeInputs.Select(".", snapshot, changes, []));
        var missing = Assert.Throws<InvalidDataException>(() =>
            ScopedScribeInputs.Select(".", snapshot, changes, [Projection]));
        Assert.Equal("projection manifest is missing: " + Projection, missing.Message);
        var local = Assert.Throws<InvalidDataException>(() => ScopedScribeInputs.Local(snapshot, changes));
        Assert.Equal("missing producer registration: Meta/ReportProducers/scribe-content.json", local.Message);
    }

    [Fact]
    public void LocalProjectionIncludesDeletedProducerInputs()
    {
        (string Path, byte[]? Body)[] files =
        [
            ("Meta/ReportProducers/scribe-content.json", """
                {"schema":"report-producer-scope-v2","registration":"lean-report-inputs.json","scope":"scribe-content","projects":[]}
                """u8.ToArray()),
            ("Meta/engineering-projects.json", """
                {"version":1,"projects":[],"historical_projects":[],"rule_build_inputs":[]}
                """u8.ToArray()),
            ("lean-report-inputs.json", """
                {"inspector_sources":{"include":[],"exclude":[]},"producer_scopes":{
                  "lean-report":{"include":[],"exclude":[]},
                  "scribe-content":{"include":[{"pattern":"Blueprint/D5/Gone.scribe.cs","optional":true}],"exclude":[]}}}
                """u8.ToArray()),
        ];
        var (snapshot, changes) = ScopedScribeInputs.Create(files, [], ["Blueprint/D5/Gone.scribe.cs"]);
        Assert.True(ScopedScribeInputs.Local(snapshot, changes));
        Assert.False(ScopedScribeInputs.Local(snapshot, RawChangeSet.Create([])));
    }

    [Fact]
    public void FixtureRootsUseModuleIdentityAndRereadAfterFailure()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var directory = root.CreateSubdirectory("Golden/Projection");
            var pilot = Path.Combine(directory.FullName, "statement-projection-pilot-v1.json");
            var expansion = Path.Combine(directory.FullName, "statement-projection-expansion-v1.json");
            Assert.Equal(pilot, Assert.Throws<FileNotFoundException>(() =>
                ScopedScribeInputs.Fixtures(root.FullName)).FileName);
            File.WriteAllText(pilot, """
                {"schema":"statement-projection-pilot-fixture-v1","declarations":[
                    {"name":"A","type":"t","kind":"theorem","source_path":"tools/lean-inspector/X/Y.lean"},
                    {"name":"B","type":"t","kind":"theorem","source_path":"tools/lean-inspector/X/Y.lean"}]}
                """);
            Assert.Equal(expansion, Assert.Throws<FileNotFoundException>(() =>
                ScopedScribeInputs.Fixtures(root.FullName)).FileName);
            File.WriteAllText(expansion, """
                {"schema":"statement-projection-expansion-fixture-v1","declarations":[]}
                """);
            Assert.Equal("X.Y", Assert.Single(ScopedScribeInputs.Fixtures(root.FullName)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
