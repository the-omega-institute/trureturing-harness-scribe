using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class PublishedScribeInputsTests
{
    private const string Asset = "tools/StrataLint.Scribe/Vendor/Katex/katex.min.js";
    private const string KatexSha256 = "e8d885505949f3a5f4abdd5dd0d53696bd1371ad26ffbf4f310dcd77c8cdae89";

    [Fact]
    public void UsesTheParserResourceInTheRunningAssembly()
    {
        Assert.Equal([Asset], PublishedScribeInputs.Read(Snapshot(Asset, KatexSha256)));
    }

    [Theory]
    [InlineData("StrataLint.Scribe.csproj")]
    [InlineData("packages.lock.json")]
    public void VerifiesTheFilesThatBuiltTheInstalledProject(string filename)
    {
        var path = "tools/StrataLint.Scribe/" + filename;
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ProducerInputs", filename));
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.Equal([path], PublishedScribeInputs.Read(Snapshot(path, digest)));
        Assert.Throws<InvalidDataException>(() => PublishedScribeInputs.Read(Snapshot(path, new string('0', 64))));
    }

    [Fact]
    public void ThePublishedProjectSatisfiesOnlyItsOwnInventoryEntry()
    {
        const string project = "tools/StrataLint.Scribe/StrataLint.Scribe.csproj";
        const string other = "tools/StrataLint.Lean/StrataLint.Lean.csproj";
        var declarations = new[] { project, other }.Select(path => new
        {
            path, assembly = Path.GetFileNameWithoutExtension(path), role = "production",
            include = Array.Empty<string>(), exclude = Array.Empty<string>(), references = Array.Empty<string>(),
            owner = (string?)null, owned_test_assembly = Path.GetFileNameWithoutExtension(path) + ".Tests",
            test_partition = (string?)null, root_namespace = "StrataLint",
            namespace_exclude = Array.Empty<string>(), global_namespace_exceptions = Array.Empty<string>()
        });
        var manifest = JsonSerializer.Serialize(new
        {
            version = 1, projects = declarations, historical_projects = Array.Empty<string>(),
            rule_build_inputs = Array.Empty<string>()
        });
        var catalog = RawRepositoryEntry.FromText("Meta/engineering-projects.json", manifest);
        var otherProject = RawRepositoryEntry.FromText(other, "<Project />");
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create([catalog, otherProject]))).Snapshot;
        Assert.Throws<InvalidDataException>(() => EngineeringProjectRegistry.Read(snapshot));
        Assert.NotNull(EngineeringProjectRegistry.Read(snapshot, [project]));
        var missing = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create([catalog]))).Snapshot;
        var error = Assert.Throws<InvalidDataException>(() => EngineeringProjectRegistry.Read(missing, [project]));
        Assert.Contains(other, error.Message);
    }

    [Fact]
    public void RequiresTheInstalledLeanRuntimeWhenTheRegisteredProjectIsAbsent()
    {
        var entry = RawRepositoryEntry.FromText(PublishedLeanProject.ManifestPath, "{}");
        var missing = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]))).Snapshot;
        var error = Assert.Throws<InvalidDataException>(() => PublishedLeanProject.Read(missing, null));
        Assert.Contains("missing installed Lean managed runtime", error.Message);
        var project = RawRepositoryEntry.FromText(PublishedLeanProject.ProjectPath, "<Project />");
        var physical = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry, project]))).Snapshot;
        Assert.Null(PublishedLeanProject.Read(physical, null));
    }

    [Theory]
    [InlineData(PublishedLeanProject.SourcesManifest)]
    [InlineData(PublishedLeanProject.EngineSourcesManifest)]
    [InlineData(PublishedLeanProject.TruthSourcesManifest)]
    [InlineData(PublishedLeanProject.EngineBuildManifest)]
    [InlineData(PublishedLeanProject.TruthBuildManifest)]
    [InlineData(PublishedLeanProject.LeanLockManifest)]
    [InlineData(PublishedLeanProject.AnalyzerManifest)]
    public void RegisteringRuntimeInputsRequiresThePublishedRuntime(string manifest)
    {
        var entry = RawRepositoryEntry.FromText(manifest, "{}");
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]))).Snapshot;
        var error = Assert.Throws<InvalidDataException>(() => PublishedLeanProject.Read(snapshot, null));
        Assert.Contains("missing runtime registration", error.Message);
    }

    [Fact]
    public void MissingSdkRulesRequireMatchingRegisteredBytesAndKeepLocalRules()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var rules = ScribeScriptHost.RulePaths(Path.Combine(root, "tools", "Architecture"));
            var installed = Path.Combine(AppContext.BaseDirectory, "Scripting");
            var source = ScribeScriptHost.RulePaths(installed);
            Directory.CreateDirectory(Path.GetDirectoryName(rules[0])!);
            File.WriteAllText(rules[0], "local policy");
            Assert.Equal(rules, PublishedLeanProject.ResolveMissingSdkRules(root, rules, installed));
            var hashes = rules.Zip(source).ToDictionary(pair => Path.GetRelativePath(root, pair.First).Replace('\\', '/'),
                pair => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(pair.Second))));
            var manifest = Path.Combine(root, PublishedLeanProject.AnalyzerManifest);
            Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            string Binding() => JsonSerializer.Serialize(new { schema = "managed-analyzer-inputs-v1", files = hashes });
            File.WriteAllText(manifest, Binding());
            Assert.Equal([rules[0], source[1], source[2]], PublishedLeanProject.ResolveMissingSdkRules(root, rules, installed));
            hashes[Path.GetRelativePath(root, rules[1]).Replace('\\', '/')] = new string('0', 64);
            File.WriteAllText(manifest, Binding());
            Assert.Throws<InvalidDataException>(() => PublishedLeanProject.ResolveMissingSdkRules(root, rules, installed));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void RegisteredReportSelectorRequiresItsRuntimeOwner()
    {
        var entry = RawRepositoryEntry.FromText(PublishedLeanProject.SelectorManifest, "{}");
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]))).Snapshot;
        var error = Assert.Throws<InvalidDataException>(() => PublishedLeanProject.Read(snapshot, null));
        Assert.Contains("missing runtime registration", error.Message);
    }

    [Fact]
    public void RejectsAnUnpublishedPathEvenIfItsDeclaredChecksumMatches()
    {
        var snapshot = Snapshot("tools/StrataLint.Lean/StrataLint.Lean.csproj", KatexSha256);
        Assert.Throws<InvalidDataException>(() => PublishedScribeInputs.Read(snapshot));
    }

    [Fact]
    public void BindsTheCompleteCompiledProjectWithOneDigest()
    {
        var files = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "ProducerInputs", "compiled-checksums.txt"))
            .Select(row => row.Split('|'))
            .ToDictionary(fields => fields[0].Replace('\\', '/').Replace("../../StrataLint.Scribe/", "tools/StrataLint.Scribe/", StringComparison.Ordinal),
                fields => fields[1].ToLowerInvariant(), StringComparer.Ordinal);
        Assert.Contains("tools/StrataLint.Scribe/Projection/PublishedScribeInputs.cs", files.Keys);
        Assert.DoesNotContain("verification/NativeArtifactManifest.cs", files.Keys);
        var records = files.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key + "\0" + pair.Value + "\n");
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(records))));
        var bound = PublishedScribeInputs.Read(Snapshot(Asset, KatexSha256, digest));
        Assert.Equal(files.Keys.Append(Asset).Order(StringComparer.Ordinal), bound.Order(StringComparer.Ordinal));
        var wrong = Assert.Throws<InvalidDataException>(() =>
            PublishedScribeInputs.Read(Snapshot(Asset, KatexSha256, new string('0', 64))));
        Assert.Contains("compiled Scribe project source checksum does not match", wrong.Message);
    }

    [Fact]
    public void RejectsChangedBytes()
    {
        var snapshot = Snapshot(Asset, new string('0', 64));
        Assert.Throws<InvalidDataException>(() => PublishedScribeInputs.Read(snapshot));
    }

    private static RepositorySnapshot Snapshot(string path, string sha256, string? compiled = null)
    {
        var fields = new Dictionary<string, object>
        {
            ["schema"] = "scribe-published-inputs-v1", ["sources"] = new[] { new { path, sha256 } }
        };
        if (compiled is not null) fields["compiled_project_sources_sha256"] = compiled;
        var json = JsonSerializer.Serialize(fields);
        var entry = new RawRepositoryEntry(PublishedScribeInputs.ManifestPath, [.. Encoding.UTF8.GetBytes(json)]);
        var result = SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]));
        return Assert.IsType<SnapshotDecodeOutcome.Decoded>(result).Snapshot;
    }
}
