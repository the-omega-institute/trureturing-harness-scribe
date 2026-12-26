using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class RetiredToolsInventoryTests
{
    [Fact]
    public void LeanPathsSendOriginalUnitsAndUseOnlyTheReturnedRanges()
    {
        var calls = 0;
        var paths = RetiredToolsInventory.LeanPaths("\udfff\0A", (args, request, limit) =>
        {
            ++calls;
            Assert.Equal(new[] { "lean-paths" }, args);
            Assert.Equal(new byte[] { 3, 0, 0, 0, 255, 223, 0, 0, 65, 0 }, request.ToArray());
            Assert.Equal(20, limit);
            return (0, [2, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0], []);
        });
        Assert.Equal(1, calls);
        Assert.Equal(new[] { "A", "\udfff" }, paths);
        Assert.Empty(RetiredToolsInventory.LeanPaths("a", (_, _, _) => (0, [0, 0, 0, 0], [])));
        Assert.Empty(RetiredToolsInventory.LeanPaths("", (_, request, _) =>
        {
            Assert.Equal(new byte[4], request.ToArray());
            return (0, [0, 0, 0, 0], []);
        }));
    }

    [Theory]
    [InlineData(0, "", 0)]
    [InlineData(0, "000000", 0)]
    [InlineData(0, "0000000000", 0)]
    [InlineData(0, "01000000", 0)]
    [InlineData(0, "01000000FFFFFFFF01000000", 0)]
    [InlineData(0, "010000000000000000000000", 0)]
    [InlineData(0, "010000000100000000000000", 0)]
    [InlineData(0, "010000000000000002000000", 0)]
    [InlineData(0, "0200000000000000010000000000000001000000", 0)]
    [InlineData(0, "010000000000000001000000", 1)]
    [InlineData(1, "010000000000000001000000", 0)]
    [InlineData(2, "00000000", 0)]
    public void LeanPathsRejectMalformedOrFailedReplies(int exit, string hex, int errors)
    {
        Assert.Throws<InvalidDataException>(() => RetiredToolsInventory.LeanPaths("a",
            (_, _, _) => (exit, Convert.FromHexString(hex), new byte[errors])));
    }

    [Fact]
    public void MissingPathSelectorCannotFallBackToManagedSelection()
    {
        Assert.Throws<InvalidDataException>(() => RetiredToolsInventory.LeanPaths("", (_, _, _) => null));
    }

    private static byte[] AffectedReply(byte tag, params int[] words)
    {
        var bytes = new byte[1 + 4 * words.Length];
        bytes[0] = tag;
        for (var i = 0; i < words.Length; ++i)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1 + 4 * i), words[i]);
        return bytes;
    }

    [Fact]
    public void AffectedChangesKeepExplicitPathsAndApplyTheNativeIndicesOnlyAfterExpansion()
    {
        // Deliberately use stand-in names. The transport must not classify them.
        var selection = RetiredToolsInventory.AffectedPaths("A\0B\0C\0D", true, (args, request, limit) =>
        {
            Assert.Equal(new[] { "lean-affected", "base" }, args);
            Assert.Equal(18, request.Length);
            Assert.Equal(61, limit);
            return (0, AffectedReply(2, 4, 0, 1, 2, 3, 4, 5, 6, 7, 1, 3, 0, 2, 3), []);
        });
        var changes = selection.SemanticChanges(() => ["tools/x", "tools/y"]);
        Assert.Equal(new[] { "A", "D", "tools/x", "tools/y" }, changes.Paths.Select(p => p.Value));
        Assert.All(changes.Entries, e => Assert.Equal(RawChangeKind.Modified, e.Kind));
        Assert.Equal(new[] { "A", "B", "C", "D" }, selection.Explicit);
        Assert.Throws<ArgumentException>(() => selection.SemanticChanges(() => ["c"]));
    }

    [Fact]
    public void ArchiveEnumerationFinishesBeforePathValidationAndPinRemoval()
    {
        static IEnumerable<string> Broken()
        {
            yield return "tools/x";
            throw new InvalidDataException("archive failure");
        }
        var selection = new AffectedSelection(["../bad", ToolsRelease.PinPath],
            new(["../bad", ToolsRelease.PinPath], 1));
        Assert.Equal("archive failure",
            Assert.Throws<InvalidDataException>(() => selection.SemanticChanges(Broken)).Message);
        Assert.Throws<ArgumentException>(() => selection.SemanticChanges(() => []));
        var collision = new AffectedSelection([ToolsRelease.PinPath, "meta/tools-release.json"],
            new([ToolsRelease.PinPath, "meta/tools-release.json"], 0));
        Assert.Throws<ArgumentException>(() => collision.SemanticChanges(() => []));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectAffectedSelectionSkipsArchiveAccess(bool hasBase)
    {
        var selection = RetiredToolsInventory.AffectedPaths("tools/x", hasBase, (args, _, _) =>
        {
            Assert.Equal(new[] { "lean-affected", hasBase ? "base" : "no-base" }, args);
            return (0, AffectedReply(0, 1, 0, 7), []);
        });
        var changes = selection.SemanticChanges(() => throw new InvalidOperationException());
        Assert.Equal("tools/x", Assert.Single(changes.Paths).Value);
    }

    [Fact]
    public void AffectedSelectionRejectsBadTagsLengthsIndicesAndFailedTransport()
    {
        static void Reject(byte[] bytes, bool hasBase = true, int code = 0, int errors = 0) =>
            Assert.Throws<InvalidDataException>(() => RetiredToolsInventory.AffectedPaths("a\0b", hasBase,
                (_, _, _) => (code, bytes, new byte[errors])));

        var valid = AffectedReply(2, 2, 0, 1, 2, 3, 0, 2, 0, 1);
        for (var i = 0; i < valid.Length; ++i) Reject(valid[..i]);
        Reject([.. valid, 0]);
        Reject(valid, false);
        Reject(valid, code: 2);
        Reject(valid, errors: 1);
        Reject([3]);
        Reject([1]);
        Reject([1, 0], false);
        Reject(AffectedReply(0, 2, 0, 1, 2, 4));
        Reject(AffectedReply(2, int.MaxValue, 0, 0));
        Reject(AffectedReply(2, 1, 0, 1, 0, 0));
        Reject(AffectedReply(2, 1, 0, 1, 1, 1, 0));
        Reject(AffectedReply(2, 1, 0, 1, -1, 1, 0));
        Reject(AffectedReply(2, 1, 0, 1, 0, 1, -1));
        Reject(AffectedReply(2, 1, 0, 1, 0, 1, 1));
        Reject(AffectedReply(2, 2, 0, 1, 2, 3, 0, 2, 1, 0));
        Reject(AffectedReply(2, 2, 0, 1, 2, 3, 0, 2, 0, 0));
        Assert.Throws<InvalidDataException>(() => RetiredToolsInventory.AffectedPaths("", true, (_, _, _) => null));
        var failure = Assert.Throws<InvalidDataException>(() =>
            RetiredToolsInventory.AffectedPaths("x", false, (_, _, _) => (0, [1], [])));
        Assert.Equal("a tools release change requires a base commit", failure.Message);
    }

    [Fact]
    public void PinInputIsTransportedVerbatimAndDigestBytesStayInOrder()
    {
        byte[] original = [0, 0xef, 0xbb, 0xbf, 0xff, 0x5c, 0x75, 0x00, 0x7f, 0x80];
        const string digest = "32cee32bc4dee184f0689b655e49ff797a061f2fa03afe19be24089e07134007";
        var calls = 0;
        Assert.Equal(digest, ToolsRelease.ReadDigest(original, (arguments, input) =>
        {
            ++calls;
            Assert.Equal(new[] { "pin", "10" }, arguments);
            Assert.Equal(original, input.ToArray());
            return (0, Convert.FromHexString(digest), []);
        }));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 31, 0)]
    [InlineData(0, 33, 0)]
    [InlineData(0, 32, 1)]
    [InlineData(1, 32, 0)]
    [InlineData(2, 32, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(137, 0, 0)]
    public void RejectsIncompleteOrFailedReplies(int status, int size, int errors)
    {
        var failure = Assert.Throws<InvalidDataException>(() =>
            ToolsRelease.ReadDigest("body"u8.ToArray(), (_, _) => (status, new byte[size], new byte[errors])));
        Assert.Equal("tools release reader failed for Meta/tools-release.json", failure.Message);
    }

    [Fact]
    public void EmptyPinIsDifferentFromAnAbsentPin()
    {
        var refusal = Assert.Throws<InvalidDataException>(() => ToolsRelease.ReadDigest(
            ReadOnlyMemory<byte>.Empty, (arguments, input) =>
            {
                Assert.Equal(new[] { "pin", "0" }, arguments);
                Assert.True(input.IsEmpty);
                return (1, [], []);
            }));
        Assert.Equal("invalid SHA-256 in Meta/tools-release.json", refusal.Message);
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Null(ToolsRelease.Current(temporary.FullName));
            var snapshot = RawRepositorySnapshot.Create([RawRepositoryEntry.FromText("README.md", "")]);
            Assert.Same(snapshot, ToolsRelease.AtRevision(temporary.FullName, snapshot, _ => true, _ => true));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AffectedPlanReusesInspectorModulesOnlyForSyntheticRemovals(bool explicitTool)
    {
        const string pin = ToolsRelease.PinPath;
        const string tool = "tools/a";
        const string digest = "archive";
        // The handoff covers 143 files, including one Lake configuration.
        var programs = Enumerable.Range(0, 142).Select(i => $"Inspector{i:D3}").ToArray();
        var files = programs.Select(name => $"tools/lean-inspector/{name}.lean")
            .Append("tools/lean-inspector/lakefile.lean").ToArray();
        var manifest = explicitTool ? pin + "\0" + tool : pin;
        var selection = RetiredToolsInventory.AffectedPaths(manifest, true, (args, input, _) =>
        {
            Assert.Equal(new[] { "lean-affected", "base" }, args);
            Assert.Equal(manifest, System.Text.Encoding.Unicode.GetString(input.Span[4..]));
            return (0, explicitTool
                ? AffectedReply(2, 2, 0, pin.Length, pin.Length + 1, manifest.Length, 0, 1, 0)
                : AffectedReply(2, 1, 0, pin.Length, 0, 1, 0), []);
        });

        RawRepositoryEntry[] entries =
        [
            RawRepositoryEntry.FromText(PublishedLeanProject.ProfilePath, "profile"),
            RawRepositoryEntry.FromText(PublishedLeanProject.ManifestPath, "binding"),
            RawRepositoryEntry.FromText(PublishedLeanProject.InspectorModulesManifest, "modules"),
            RawRepositoryEntry.FromText("Meta/ReportProducers/scribe-content.json", """
                {"schema":"report-producer-scope-v2","registration":"lean-report-inputs.json","scope":"scribe-content","projects":[]}
                """),
            RawRepositoryEntry.FromText(ReportProducerScope.InputManifest, """
                {"inspector_sources":{"include":[],"exclude":[]},"producer_scopes":{
                  "lean-report":{"include":[
                    {"pattern":"Meta/ReportProducers/lean-managed-project.json","optional":false},
                    {"pattern":".config/mise/conf.d/compiled-judge-runtime.toml","optional":false}
                  ],"exclude":[]},"scribe-content":{"include":[],"exclude":[]}}}
                """),
            RawRepositoryEntry.FromText(ReportProducerScope.EngineeringManifest,
                """{"version":1,"projects":[],"historical_projects":[],"rule_build_inputs":[]}""")
        ];
        var inventory = entries.Select(e => new RepositoryPathInventoryEntry(e.Path, "100644", "regular", "100644", null));
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries, [.. inventory]))).Snapshot;
        var sources = Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(RawRepositorySnapshot.Create(
            files.Select(path => RawRepositoryEntry.FromText(path, "import Lean\n"))))).Snapshot;
        var calls = 0;
        using var output = new StringWriter();
        var exit = PullRequestLeanChecks.Plan("host", selection, output,
            observe => { observe(digest); return files; },
            (changes, archive) =>
            {
                Assert.Equal(digest, archive);
                Assert.Equal(files, changes.Paths.Select(path => path.Value));
                return (snapshot, null);
            },
            _ => new(new HashSet<string>(), new Dictionary<string, IReadOnlySet<string>>(),
                sources, files.ToHashSet(StringComparer.Ordinal), null),
            (root, args, facts) =>
            {
                calls++;
                Assert.Equal("host", root);
                Assert.Equal("unchanged", args[0]);
                Assert.Equal(digest, args[1]);
                Assert.Equal("143", args[3]);
                Assert.Equal(Enumerable.Repeat((byte)1, 286), facts.ToArray());
                return true;
            });

        Assert.Equal(0, exit);
        using var plan = JsonDocument.Parse(output.ToString());
        var planned = plan.RootElement.GetProperty("programs").EnumerateArray().Select(p => p.GetString());
        Assert.Equal<string?>(explicitTool ? programs : [], planned);
        Assert.Equal(explicitTool ? 0 : 1, calls);
    }

    [Theory]
    [InlineData("matching")]
    [InlineData("changed-mode")]
    [InlineData("missing-source")]
    [InlineData("missing-change")]
    [InlineData("missing-both")]
    [InlineData("mixed")]
    [InlineData("explicit-source")]
    [InlineData("unregistered")]
    [InlineData("registration-change")]
    [InlineData("indexed-absent")]
    [InlineData("not-retired")]
    [InlineData("rejected")]
    public void PlannerOffersOnlyAuthenticatedSyntheticRemovals(string scenario)
    {
        const string path = "tools/lean-inspector/Inspector.lean";
        string[] bindings = [PublishedLeanProject.ProfilePath, PublishedLeanProject.ManifestPath,
            PublishedLeanProject.InspectorModulesManifest, ReportProducerScope.InputManifest];
        var entries = bindings.Select(name => RawRepositoryEntry.FromText(name, name)).ToList();
        var inventory = bindings.Select(name => new RepositoryPathInventoryEntry(name, "100644", "regular",
            scenario == "changed-mode" ? "100755" : "100644", null)).ToList();
        if (scenario == "indexed-absent") inventory.Add(new(path, "100644", "absent", null, null));
        RepositorySnapshot Decode() => Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries, [.. inventory]))).Snapshot;
        var snapshot = Decode();
        const string second = "tools/lean-inspector-interface/Core.lean";
        if (scenario is not ("missing-source" or "missing-both"))
            entries.Add(RawRepositoryEntry.FromText(path, "import Lean"));
        if (scenario != "mixed") entries.Add(RawRepositoryEntry.FromText(second, "import Lean"));
        var files = new SortedSet<string>(StringComparer.Ordinal) { path, second };
        var project = new PublishedLeanProject.Inputs(new HashSet<string>(), new Dictionary<string, IReadOnlySet<string>>(),
            Decode(), scenario == "unregistered" ? null : files, null);
        var changes = RawChangeSet.Create(scenario switch
        {
            "registration-change" => [path, second, bindings[0]],
            "missing-change" or "missing-both" or "mixed" => [second],
            _ => [path, second],
        });
        var calls = 0;
        bool Decide(string root, IReadOnlyList<string> args, ReadOnlyMemory<byte> observations)
        {
            calls++;
            Assert.Equal("host", root);
            Assert.Equal("unchanged", args[0]);
            Assert.Equal("digest", args[1]);
            Assert.Equal(64, args[2].Length);
            Assert.Equal(4, args.Count);
            Assert.Equal("2", args[3]);
            // The interface path sorts first. Each pair is (changed, present).
            byte[] expected = scenario switch
            {
                "missing-source" => [1, 1, 1, 0],
                "missing-change" => [1, 1, 0, 1],
                "missing-both" => [1, 1, 0, 0],
                "mixed" => [1, 0, 0, 1],
                _ => [1, 1, 1, 1],
            };
            Assert.Equal(expected, observations.ToArray());
            return scenario == "matching";
        }
        var retained = RetiredToolsInventory.UnchangedModules("host",
            scenario == "not-retired" ? null : "digest", snapshot, project, changes,
            scenario == "explicit-source" ? [path] : [ToolsRelease.PinPath], Decide);
        Assert.Equal(scenario is "matching" or "rejected" or "missing-source" or "missing-change"
            or "missing-both" or "mixed" ? 1 : 0, calls);
        Assert.Same(scenario == "matching" ? files : null, retained);
        Assert.True(changes.ContainsPath(second));
        Assert.Equal(scenario is not ("missing-change" or "missing-both" or "mixed"), changes.ContainsPath(path));
    }

    [Theory]
    [InlineData("Meta/tools-release.json")]
    [InlineData("build/tools-releases/archive.tar.gz")]
    public void PlannerAcceptsMissingPathsThroughPlainOrLinkedDirectories(string relativePath)
    {
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(temporary.FullName, relativePath);
            var parent = Path.GetDirectoryName(path)!;
            Assert.True(ToolsRelease.IsPlannerPathAbsent(path));

            Directory.CreateDirectory(parent);
            Assert.True(ToolsRelease.IsPlannerPathAbsent(path));
            Directory.Delete(parent);

            var target = temporary.CreateSubdirectory("target");
            Directory.CreateSymbolicLink(parent, target.FullName);
            Assert.True(ToolsRelease.IsPlannerPathAbsent(path));
            File.WriteAllText(Path.Combine(target.FullName, Path.GetFileName(path)), "present");
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Meta/tools-release.json", "Meta")]
    [InlineData("build/tools-releases/archive.tar.gz", "build")]
    [InlineData("build/tools-releases/archive.tar.gz", "build/tools-releases")]
    public void PlannerRefusesObstructedAncestors(string relativePath, string blockedPath)
    {
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(temporary.FullName, relativePath);
            var obstruction = Path.Combine(temporary.FullName, blockedPath);
            Directory.CreateDirectory(Path.GetDirectoryName(obstruction)!);
            File.WriteAllText(obstruction, "regular file");
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));

            File.Delete(obstruction);
            var target = Path.Combine(temporary.FullName, "target");
            Directory.CreateSymbolicLink(obstruction, target);
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));

            File.WriteAllText(target, "regular file");
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Fact]
    public void InventoryUsesAuthenticatedVirtualPathsAndRechecksAWarmArchive()
    {
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            var archive = Path.Combine(temporary.FullName, "tools.tar.gz");
            using (var file = File.Create(archive))
            using (var gzip = new GZipStream(file, CompressionMode.Compress))
            using (var tar = new TarWriter(gzip))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "tools"));
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "tools/bin/run")
                {
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserExecute,
                    DataStream = new MemoryStream([2]),
                });
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "tools/LICENSE")
                {
                    DataStream = new MemoryStream([1]),
                });
            }

            var digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
            using var output = new StringWriter();
            RetiredToolsInventory.Write(archive, digest, output);
            Assert.Equal($"{digest}\t2\ntools/LICENSE\ntools/bin/run\n", output.ToString());

            File.WriteAllText(archive, "different bytes");
            var rejected = Assert.Throws<InvalidDataException>(() => RetiredToolsInventory.Write(archive, digest, TextWriter.Null));
            Assert.Contains("tools release digest mismatch", rejected.Message, StringComparison.Ordinal);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }
}
