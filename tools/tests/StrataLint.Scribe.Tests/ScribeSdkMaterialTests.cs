using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class ScribeSdkMaterialTests
{
    private const string Manifest = "Meta/ReportProducers/managed-analyzer-inputs.json";
    private const string Pin = "Meta/tools-release.json";
    private const string Symbols = "tools/Architecture/BannedSymbols.txt";
    private const string GuidRule = "tools/Architecture/BannedSymbols.Guid.txt";
    private const string Determinism = "tools/Architecture/BannedSymbols.Determinism.txt";

    private static RepositorySnapshot Snapshot(string manifest, string? indexed = null, string? mode = null)
    {
        var raw = RawRepositorySnapshot.Create([RawRepositoryEntry.FromText(Manifest, manifest)],
            indexed is null ? [] : [new RepositoryPathInventoryEntry(indexed, mode, "absent", null, null)]);
        return Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(raw)).Snapshot;
    }

    [Fact]
    public void SelectionReadsTheDeclarationOnlyForMissingUnchangedRules()
    {
        var changes = RawChangeSet.Create([GuidRule, Determinism]);
        IEnumerable<RepositoryFile> Read(string path, string? mode) =>
            RegisteredCheckMaterials.ReadScribeSdkRules(Snapshot("{}", path, mode), changes, AppContext.BaseDirectory);
        Assert.Empty(Read(Pin, "100644"));
        Assert.Empty(Read(Symbols, "100755"));
        var missing = Read(Symbols, null);
        Assert.Equal(0, ScribeSdkAdmission.Check(".", [], null, missing).ExitCode);
        var noHost = ScribeSdkAdmission.Check(".", ["Blueprint/A.scribe.cs"], "relative-dotnet", missing);
        Assert.Equal(2, noHost.ExitCode);
        Assert.StartsWith("a readable absolute SDK host path is required", noHost.InfrastructureFailure);
        var error = Assert.Throws<InvalidDataException>(() => missing.ToArray());
        Assert.StartsWith($"invalid analyzer declaration: {Manifest}:", error.Message);
        Assert.Empty(RegisteredCheckMaterials.ReadScribeSdkRules(Snapshot("{}"),
            RawChangeSet.Create([Symbols, GuidRule, Determinism]), AppContext.BaseDirectory));
    }

    [Fact]
    public void LocalAndChangedRulesLeaveOnlyTheMissingUnchangedMember()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var directory = root.CreateSubdirectory("Scripting");
            var member = Path.Combine(directory.FullName, Path.GetFileName(Determinism));
            var bytes = "determinism\r\n"u8.ToArray();
            File.WriteAllBytes(member, bytes);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var files = new Dictionary<string, string>
            {
                [Symbols] = Convert.ToHexStringLower(SHA256.HashData("main"u8)),
                [GuidRule] = Convert.ToHexStringLower(SHA256.HashData("guid"u8)),
                [Determinism] = digest
            };
            var declaration = JsonSerializer.Serialize(new { schema = "managed-analyzer-inputs-v1", files });
            var changes = RawChangeSet.Create([GuidRule]);
            var local = RawRepositoryEntry.FromText(Symbols, "local policy");
            IEnumerable<RepositoryFile> Read(params RawRepositoryEntry[] entries)
            {
                var raw = RawRepositorySnapshot.Create(entries);
                var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(raw)).Snapshot;
                return RegisteredCheckMaterials.ReadScribeSdkRules(snapshot, changes, root.FullName);
            }

            Assert.Empty(Read(local));
            var selected = Read(local, RawRepositoryEntry.FromText(Manifest, declaration));
            var rule = Assert.Single(selected);
            Assert.Equal(Determinism, rule.Path.Value);
            Assert.Equal(bytes, rule.RawBytes.ToArray());
            File.WriteAllText(member, "changed");
            var error = Assert.Throws<InvalidDataException>(() => selected.ToArray());
            Assert.Equal($"invalid published analyzer material: {Determinism}: published member SHA-256 mismatch", error.Message);
            File.WriteAllBytes(member, bytes);
            Assert.Equal(bytes, Assert.Single(selected).RawBytes.ToArray());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void BatchConsumesVerifiedBytesAndRechecksTheNextRead()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var scripting = root.CreateSubdirectory("Scripting");
            string Member(string path) => Path.Combine(scripting.FullName, Path.GetFileName(path));
            string[] rules = [Symbols, Determinism, GuidRule];
            foreach (var rule in rules) File.WriteAllText(Member(rule), rule);
            var files = rules.ToDictionary(rule => rule,
                rule => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Member(rule)))));
            var snapshot = Snapshot(JsonSerializer.Serialize(new { schema = "managed-analyzer-inputs-v1", files }));
            var published = RegisteredCheckMaterials.ReadScribeSdkRules(snapshot, RawChangeSet.Create([]), root.FullName);
            var verified = published.ToArray();
            File.WriteAllText(Member(Symbols), "changed");
            var error = Assert.Throws<InvalidDataException>(() => published.ToArray());
            Assert.Equal($"invalid published analyzer material: {Symbols}: published member SHA-256 mismatch", error.Message);

            foreach (var path in new[] { "Directory.Build.props", ".editorconfig", "Directory.Packages.props", "global.json" })
                File.WriteAllText(Path.Combine(root.FullName, path), "");
            string directory;
            using (var batch = ScribeSdkBatch.Create(root.FullName, ["Blueprint/A.scribe.cs"], verified))
            {
                directory = Path.GetDirectoryName(batch.ProjectPath)!;
                var project = XDocument.Load(Path.Combine(directory, "0", "definition.csproj"));
                var inputs = project.Descendants("AdditionalFiles").Select(node => node.Attribute("Include")!.Value);
                Assert.Equal(rules, inputs.Select(File.ReadAllText));
                var analyzers = project.Descendants("Analyzer").Select(item => item.Attribute("Include")!.Value).ToArray();
                Assert.NotEmpty(analyzers);
                var packageRoot = Path.Combine(AppContext.BaseDirectory, "Scripting", "Analyzers") + Path.DirectorySeparatorChar;
                Assert.All(analyzers, path =>
                {
                    Assert.StartsWith(packageRoot, Path.GetFullPath(path), StringComparison.Ordinal);
                    Assert.True(File.Exists(path));
                });
            }
            Assert.False(Directory.Exists(directory));
            File.WriteAllText(Member(Symbols), Symbols);
            Assert.Equal(rules.Order(), published.Select(file => file.Path.Value).Order());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
