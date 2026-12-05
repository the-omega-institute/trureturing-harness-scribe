using System.Security.Cryptography;
using Trureturing.Truth;
using Xunit;
using Xunit.Abstractions;

namespace StrataLint.Scribe.Tests;

public sealed class TruthAssemblyComparisonTests(ITestOutputHelper output)
{
    // Keep the original fixture producer and trust claims so its wire bytes can be compared directly.
    private static readonly TruthReleaseProducer Producer = new(
        "the-omega-institute/trureturing-tools", new string('e', 40), ReadOnly: true);
    private static readonly TruthReleaseTrust Trust = new(CommitOnProtectedDev: true,
        [new("engineering", "success"), new("current", "success")], BlessedBy: null);

    [Theory]
    [Trait("Category", "TruthAssemblyComparison")]
    [InlineData("ordinary", false, false)]
    [InlineData("annotated", true, false)]
    [InlineData("paired", false, true)]
    public void NativeExporterMatchesManagedBundleAndDag(string name, bool annotated, bool paired)
    {
        var source = RequiredEnvironmentPath("TRUTH_ASSEMBLY_FIXTURE");
        var exporter = RequiredEnvironmentPath("TRUTH_RELEASE_NATIVE_EXPORTER");
        using var scratch = new FixtureDirectory();
        var fixture = TruthAssemblyFixture.Create(scratch.Path, source, annotated, paired);
        var managed = Assemble(fixture, "managed", nativeExporter: null);
        var native = Assemble(fixture, "native", exporter);

        var files = ArtifactNames(managed);
        Assert.Equal(files, ArtifactNames(native));
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        const string export = "bundle/truth-export.v1.json";
        Assert.Contains(export, files);
        foreach (var file in files.OrderBy(file => file != export))
        {
            var expected = File.ReadAllBytes(Path.Combine(managed, file));
            var actual = File.ReadAllBytes(Path.Combine(native, file));
            var expectedDigest = Digest(expected);
            var actualDigest = Digest(actual);
            Assert.True(expected.AsSpan().SequenceEqual(actual),
                $"{name} issued bytes differ for {file}: managed {expectedDigest}, native {actualDigest}");
            hashes.Add(file, $"{actualDigest}  {file}");
        }

        var baseline = Path.Combine(AppContext.BaseDirectory, "TruthAssembly", $"{name}.sha256");
        Assert.Equal(File.ReadAllLines(baseline), hashes.Values);
        output.WriteLine($"{name} {fixture.Commit} {fixture.Tree}");
        foreach (var hash in hashes.Values)
            output.WriteLine(hash);
    }

    private static string Assemble(TruthAssemblyFixture fixture, string name, string? nativeExporter)
    {
        var output = Directory.CreateDirectory(Path.Combine(fixture.WorkingDirectory, name)).FullName;
        var bundle = Directory.CreateDirectory(Path.Combine(output, "bundle")).FullName;
        var dag = Path.Combine(output, "DAG.md");
        OfflineTruthAssembler.Assemble(fixture.Root, fixture.Commit, fixture.Tree, fixture.Report,
            fixture.Pack, fixture.PackDigest, bundle, dag,
            "the-omega-institute/trureturing", Producer, Trust, "2026-08-23T00:00:00Z", nativeExporter);
        return output;
    }

    private static string[] ArtifactNames(string output)
    {
        Assert.Equal(new[] { "bundle" }, Directory.GetDirectories(output).Select(Path.GetFileName));
        Assert.Equal(new[] { "DAG.md" }, Directory.GetFiles(output).Select(Path.GetFileName));
        return ["DAG.md", .. Directory.EnumerateFiles(Path.Combine(output, "bundle"), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(output, path))
            .Order(StringComparer.Ordinal)];
    }

    private static string RequiredEnvironmentPath(string name)
    {
        var path = Environment.GetEnvironmentVariable(name);
        Assert.False(string.IsNullOrWhiteSpace(path), $"{name} is required for the Truth assembly comparison.");
        return Path.GetFullPath(path!);
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class FixtureDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = System.IO.Directory.CreateTempSubdirectory("truth-assembly-");

        internal string Path => directory.FullName;

        public void Dispose() => directory.Delete(recursive: true);
    }
}
