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
    public void RejectsAnUnpublishedPathEvenIfItsDeclaredChecksumMatches()
    {
        var snapshot = Snapshot("tools/StrataLint.Lean/StrataLint.Lean.csproj", KatexSha256);
        Assert.Throws<InvalidDataException>(() => PublishedScribeInputs.Read(snapshot));
    }

    [Fact]
    public void RejectsChangedBytes()
    {
        var snapshot = Snapshot(Asset, new string('0', 64));
        Assert.Throws<InvalidDataException>(() => PublishedScribeInputs.Read(snapshot));
    }

    private static RepositorySnapshot Snapshot(string path, string sha256)
    {
        var json = JsonSerializer.Serialize(new { schema = "scribe-published-inputs-v1", sources = new[] { new { path, sha256 } } });
        var entry = new RawRepositoryEntry(PublishedScribeInputs.ManifestPath, [.. Encoding.UTF8.GetBytes(json)]);
        var result = SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]));
        return Assert.IsType<SnapshotDecodeOutcome.Decoded>(result).Snapshot;
    }
}
