using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

[Collection("Scoped Report selection")]
public sealed class SelectedEmissionTests
{
    [Fact]
    public void ReadsProtectedScopedReportWithThePublishedModuleDigest() => CheckPublishedModule(null);

    internal static void CheckPublishedModule(ScopedReportInput.Rows? rows)
    {
        var root = Directory.CreateTempSubdirectory();
        const string variable = "STRATALINT_REPORT_FACT_SELECTION";
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            const string file = "Trureturing.lean";
            const string source = "axiom probe : Prop\n";
            const string material = "statement-v1(test)";
            var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(
                RawRepositorySnapshot.Create([RawRepositoryEntry.FromText(file, source)]))).Snapshot;
            var declaration = new LeanDeclaration("probe", "axiom", material, [])
            {
                NameKey = "ns(n0,5:probe)",
            };
            var reportPath = Path.Combine(root.FullName, "report.json");
            RawLeanReportArtifact.WriteFile(reportPath, snapshot, LeanAxiomReport.Create(
                new Dictionary<string, LeanFileReport> { [file] = new([], [declaration]) }));
            var singleton = File.ReadAllText(reportPath)
                .Replace("\"imports\": []", "\"imports\": [\"Init\"]", StringComparison.Ordinal);
            var moduleDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(singleton)));
            var scoped = singleton.Replace("stratalint-raw-lean-report-v4",
                "stratalint-scoped-lean-report-facts-v1", StringComparison.Ordinal);
            var selectionPath = Path.Combine(root.FullName, "selection.json");
            Environment.SetEnvironmentVariable(variable, selectionPath);

            var scope = LeanReportScope.Create(snapshot, [RepoPath.CreateKnown(file)]);
            LeanAxiomReport Read(string body)
            {
                File.WriteAllText(reportPath, body);
                return rows is null
                    ? RawLeanReportArtifact.ReadFileForScope(reportPath, scope, validateMaterials: true)
                    : RawLeanReportArtifact.ReadFileForScope(reportPath, scope, validateMaterials: true, bind: rows.Bind);
            }

            void Reject(string body, string message) =>
                Assert.Equal(message, Assert.Throws<FormatException>(() => Read(body)).Message);

            void Select(string? digest) => File.WriteAllText(selectionPath, JsonSerializer.Serialize(new
            {
                schema = "lean-report-fact-selection-v1",
                rows = digest is null ? [] : new Dictionary<string, string> { ["Trureturing"] = digest },
            }));

            Select(moduleDigest);
            Assert.Equal(material, Read(scoped).Files.Single().Value.Declarations.Single().LoadTypeRepresentation());
            const string mismatch = "Scoped report differs from protected module: Trureturing";
            Reject(scoped.Replace("\"name\": \"probe\"", "\"name\": \"altered\"", StringComparison.Ordinal), mismatch);
            var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
            var malformed = scoped.Replace("\"" + hash + "\"", "42", StringComparison.Ordinal);
            var wrongPath = malformed.Replace(file, "trureturing.lean", StringComparison.Ordinal);
            Reject(wrongPath.Replace("\"Trureturing\"", "\"Unknown\"", StringComparison.Ordinal),
                "Raw Lean report contains unknown module Unknown.");
            Reject(wrongPath, "Raw Lean report maps Trureturing to unexpected path trureturing.lean.");
            Reject(malformed, "Raw Lean report field source_sha256 must be a string.");
            Select("");
            Reject(scoped.Replace(hash, hash[7..], StringComparison.Ordinal),
                "Raw Lean report source hash does not match Trureturing.lean.");
            Reject(scoped, mismatch);
            Select(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(singleton.TrimEnd('\n')))));
            Reject(scoped, mismatch);
            Select(moduleDigest + "\0");
            Reject(scoped, mismatch);

            // An absent row key keeps statement checks. An exact protected row
            // may skip recomputing the ID but still needs explicit target material.
            using (var statement = JsonDocument.Parse(scoped))
            {
                var id = statement.RootElement.GetProperty("modules")[0].GetProperty("declarations")[0]
                    .GetProperty("statement_id").GetString()!;
                var badId = scoped.Replace(id, "sha256:" + new string('0', 64), StringComparison.Ordinal);
                Select(null);
                Assert.Single(Read(scoped).Files);
                Assert.Equal("Scoped Lean report statement identity does not match material: Trureturing.lean:probe.",
                    Assert.Throws<InvalidDataException>(() => Read(badId)).Message);
                var altered = singleton.Replace(id, "sha256:" + new string('0', 64), StringComparison.Ordinal);
                Select(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(altered))));
                Assert.Single(Read(badId).Files);
            }
            Select(moduleDigest);
            var materials = RawLeanReportArtifact.MaterialsPath(reportPath);
            File.Delete(materials);
            System.IO.Compression.ZipFile.Open(materials, System.IO.Compression.ZipArchiveMode.Create).Dispose();
            Assert.StartsWith("Lean statement material archive is missing sha256/",
                Assert.Throws<InvalidDataException>(() => Read(scoped)).Message, StringComparison.Ordinal);

            Environment.SetEnvironmentVariable(variable, null);
            Reject(scoped, "Lean report schema must be stratalint-scoped-lean-report-v2.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void SnapshotUsesTheIssuedScopesAndInventoryOrder()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var commands = new SnapshotCommandMock(root.FullName);
            commands.Tracked.AddRange(["z", "unselected"]);
            commands.Untracked.Add("a");
            foreach (var name in new[] { "a", "z", "unselected" })
                File.WriteAllText(Path.Combine(root.FullName, name), name);
            var steps = new List<int>();
            using var library = new ReportGitInventory((op, bytes) =>
            {
                steps.Add(op);
                if (op == 1)
                {
                    Assert.Equal("a\0"u8.ToArray(), bytes);
                    return "[\"a\"]"u8.ToArray();
                }
                using var json = JsonDocument.Parse(bytes);
                var request = json.RootElement;
                if (op == 0)
                {
                    Assert.Equal([":(literal)z", ":(literal)a"], Assert.IsType<string[]>(request.GetProperty("paths").Deserialize<string[]>()));
                    Assert.Equal(steps.Count == 1 ? null : root.FullName, request.GetProperty("root").GetString());
                    return "[[\"--\",\":(literal)z\",\":(literal)a\"]]"u8.ToArray();
                }
                Assert.Equal(3, op);
                Assert.Equal(1, request.GetProperty("tracked").GetInt32());
                Assert.Equal(0, request.GetProperty("pinned").GetInt32());
                Assert.Equal(["z", "a"], Assert.IsType<string[]>(request.GetProperty("paths").Deserialize<string[]>()));
                return "[1,0]"u8.ToArray();
            });
            var result = GitRepositorySnapshotReader.ReadCurrent(root.FullName,
                pathspecs: [":(literal)z", ":(literal)a"], inventory: library);
            Assert.Equal([0, 0, 1, 3], steps);
            Assert.Equal(["a", "z"], result.PathInventory.Select(item => item.Path));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void InventoryReportsTheConflictingPathAndRejectsRelativeLibraries()
    {
        Assert.Null(ReportGitInventory.Open(null));
        Assert.Throws<InvalidDataException>(() => ReportGitInventory.Open("relative/library"));
        using var library = new ReportGitInventory((op, bytes) =>
        {
            Assert.Equal(2, op);
            Assert.Equal("[[null,\"100644\"],[\"100644\",\"100755\"]]", Encoding.UTF8.GetString(bytes));
            return "1"u8.ToArray();
        });
        var error = Assert.Throws<InvalidOperationException>(() => library.RequireStableModes(
            new() { ["changed"] = new("100644", "old") },
            new() { ["added"] = new("100644", "new"), ["changed"] = new("100755", "new") }));
        Assert.EndsWith(": changed", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(17, false)]
    [InlineData(0, true)]
    [InlineData(17, true)]
    public void ReportConsumerResolvesCurrentGitInventoryBeforeStarting(int status, bool aggregate)
    {
        var root = Directory.CreateTempSubdirectory("scribe inventory ");
        try
        {
            foreach (var profile in new[] { "scoped-report-workspace", "current-admission" })
            {
                var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "Meta", profile));
                File.WriteAllText(Path.Combine(dir.FullName, "mise.toml"), "");
            }
            if (aggregate) File.WriteAllText(Path.Combine(root.FullName, "Meta", "tools-release.json"), "{}");
            var consumer = new ProcessStartInfo("consumer");
            consumer.Environment.Clear();
            consumer.Environment["STRATALINT_LEAN_PRODUCER_DLL"] = "producer";
            consumer.Environment["TRURETURING_REG_MANIFEST"] = "manifest";
            consumer.Environment["TRURETURING_INTERFACE_INVENTORY"] = "interface";
            var count = 0;
            int Lookup(ProcessStartInfo command, Stream? output)
            {
                count++;
                Assert.Equal("mise", command.FileName);
                Assert.Equal(["-C", Path.Combine(root.FullName, "Meta", "current-admission"),
                    "where", "http:trureturing-admission"], command.ArgumentList);
                output!.Write(Encoding.UTF8.GetBytes(root.FullName + "\n"));
                return status;
            }
            Assert.Equal(status, SelectedEmission.BindReportConsumer(root.FullName, consumer, Lookup));
            Assert.Equal(1, count);
            const string key = "SCRIBE_GIT_INVENTORY";
            if (status == 0)
                Assert.Equal(Path.Combine(root.FullName, "managed", "trureturing-engineering"), consumer.Environment[key]);
            else
                Assert.False(consumer.Environment.ContainsKey(key));
            consumer.Environment[key] = Path.Combine(root.FullName, "explicit");
            Assert.Equal(0, SelectedEmission.BindReportConsumer(root.FullName, consumer, Lookup));
            Assert.Equal(1, count);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReadsScopedLeanInputsWithoutOpeningAnUnselectedToolsRelease()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var commands = new SnapshotCommandMock(root.FullName);
            commands.Untracked.AddRange(["D5/Example.lean", "Meta/tools-release.json"]);
            Directory.CreateDirectory(Path.Combine(root.FullName, "D5"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Meta"));
            File.WriteAllText(Path.Combine(root.FullName, "D5", "Example.lean"), "def exampleValue := 1");
            var digest = new string('a', 64);
            var pin = Path.Combine(root.FullName, "Meta", "tools-release.json");
            File.WriteAllText(pin, $$"""{"sha256":"{{digest}}"}""");

            var inputs = GitRepositorySnapshotReader.ReadCurrent(root.FullName,
                pathspecs: ["D5", "Reg", "Trureturing.lean", ":(glob)Meta/*"]);
            Assert.Contains(inputs.Entries, file => file.Path == "D5/Example.lean");
            Assert.Contains(inputs.Entries, file => file.Path == "Meta/tools-release.json");

            var archive = Path.Combine(root.FullName, "build", "tools-releases", digest + ".tar.gz");
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            File.WriteAllText(archive, "corrupt archive");
            Assert.Throws<InvalidDataException>(() => GitRepositorySnapshotReader.ReadCurrent(root.FullName));
            Assert.Throws<InvalidDataException>(() => GitRepositorySnapshotReader.ReadCurrent(root.FullName,
                pathspecs: ["D5", ":(glob)tools/**"]));
            Assert.Throws<InvalidDataException>(() => GitRepositorySnapshotReader.ReadCurrent(root.FullName,
                pathspecs: [":(glob)*/**"]));
            File.CreateSymbolicLink(Path.Combine(root.FullName, "D5", "from-tools"), "../tools/referent");
            commands.Untracked.Add("D5/from-tools");
            Assert.Throws<InvalidDataException>(() => GitRepositorySnapshotReader.ReadCurrent(root.FullName,
                pathspecs: ["D5"]));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("aggregate")]
    [InlineData("older-host")]
    [InlineData("standalone")]
    public void ConsumerUsesTheDeclaredInterfaceWithoutOverridingSuppliedTools(string scenario)
    {
        var root = Directory.CreateTempSubdirectory("scribe report consumer ");
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(root.FullName, "Meta", "scoped-report-workspace"));
            if (scenario != "older-host") File.WriteAllText(Path.Combine(workspace.FullName, "mise.toml"), "");
            if (scenario == "aggregate") File.WriteAllText(Path.Combine(root.FullName, "Meta", "tools-release.json"), "{}");
            var consumer = new ProcessStartInfo("report-consumer");
            consumer.Environment.Clear();
            consumer.Environment["STRATALINT_LEAN_PRODUCER_DLL"] = "explicit producer";
            consumer.Environment["TRURETURING_REG_MANIFEST"] = "explicit manifest";
            consumer.Environment["TRURETURING_INTERFACE_INVENTORY"] = "explicit interface";

            Assert.Equal(0, SelectedEmission.BindReportConsumer(root.FullName, consumer));
            Assert.Equal("explicit producer", consumer.Environment["STRATALINT_LEAN_PRODUCER_DLL"]);
            Assert.Equal("explicit manifest", consumer.Environment["TRURETURING_REG_MANIFEST"]);
            Assert.Equal("explicit interface", consumer.Environment["TRURETURING_INTERFACE_INVENTORY"]);
            if (scenario == "standalone")
            {
                Assert.Equal("explicit interface", consumer.Environment["SCRIBE_LEAN_INTERFACE_INVENTORY"]);
                consumer.Environment["SCRIBE_LEAN_INTERFACE_INVENTORY"] = "explicit renderer interface";
                Assert.Equal(0, SelectedEmission.BindReportConsumer(root.FullName, consumer));
                Assert.Equal("explicit renderer interface", consumer.Environment["SCRIBE_LEAN_INTERFACE_INVENTORY"]);
            }
            else
            {
                Assert.False(consumer.Environment.ContainsKey("SCRIBE_LEAN_INTERFACE_INVENTORY"));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ScopedInterfaceUsesDeclaredBytesAndPreservesIndexedSources()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("scribe-interface ");
        try
        {
            const string source = "tools/lean-inspector-interface/Contract/Source.lean";
            var empty = RawRepositorySnapshot.Create([], []);
            var binary = Path.Combine(root.FullName, "inventory");
            (int, byte[], byte[]) Execute(string executable, IReadOnlyList<string> arguments)
            {
                Assert.Equal(binary, executable);
                Assert.Equal(["--ledger-sources", root.FullName], arguments);
                return (File.Exists(Path.Combine(root.FullName, "response.json")) ? 0 : 19,
                    File.Exists(Path.Combine(root.FullName, "response.json"))
                        ? File.ReadAllBytes(Path.Combine(root.FullName, "response.json")) : [],
                    Encoding.UTF8.GetBytes("inventory failure"));
            }
            var file = Path.Combine(root.FullName, "response.json");
            var row = """{"path":"PATH","bytes":[97,98]}""".Replace("PATH", source, StringComparison.Ordinal);
            File.WriteAllText(file, "[" + row + "]");
            var result = LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, binary, Execute);
            var entry = Assert.Single(result.Entries);
            Assert.Equal(source, entry.Path);
            Assert.Equal(new byte[] { 97, 98 }, entry.Bytes.ToArray());

            foreach (var invalid in new[] { "[]", "[" + row + "," + row + "]", "{}",
                "[" + row.Replace(source, "../outside.lean", StringComparison.Ordinal) + "]" })
            {
                File.WriteAllText(file, invalid);
                Assert.Throws<InvalidDataException>(() => LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, binary, Execute));
            }
            File.Delete(file);
            Assert.Throws<InvalidDataException>(() => LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, binary, Execute));
            var tracked = RawRepositorySnapshot.Create([], [new(source, "100644", "absent", null, null)]);
            var aggregate = RawRepositorySnapshot.Create([RawRepositoryEntry.FromText("Meta/tools-release.json", "{}")], []);
            foreach (var snapshot in new[] { tracked, aggregate })
                Assert.Same(snapshot, LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, snapshot, binary, Execute));
            Assert.Same(empty, LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, null));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

}
