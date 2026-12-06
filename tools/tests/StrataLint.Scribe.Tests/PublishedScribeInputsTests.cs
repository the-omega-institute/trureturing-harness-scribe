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
