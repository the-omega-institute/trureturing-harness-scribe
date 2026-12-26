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
    public void FrozenAnnotationUpdateKeepsOwnerAndLeavesSourceChangesInScope()
    {
        const string root = "unmaterialized-test-host";
        const string owner = "D5/Owner.lean";
        const string state = "Golden/Frozen/state/D5/Owner.lean.json";
        const string pin = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string replacementPin = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string identity = "ns(n0,5:probe)";
        string Record(string hash = pin, string kind = "theorem", string annotations = "") =>
            $"{{\"statement_id\":\"{hash}\",\"declarations\":[{{\"declaration_name_key\":\"{identity}\",\"kind\":\"{kind}\"{annotations}}}]}}\n";
        RepositorySnapshot Snapshot(params RawRepositoryEntry[] entries) =>
            Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries))).Snapshot;
        RepositorySnapshot Candidate(string record) => Snapshot(
            RawRepositoryEntry.FromText(owner, "theorem probe : True := trivial\n"),
            RawRepositoryEntry.FromText("D5/Consumer.lean", "import D5.Owner\n"),
            RawRepositoryEntry.FromText(state, record),
            RawRepositoryEntry.FromText("Meta/ReportProducers/scribe-content.json", """
                {"schema":"report-producer-scope-v2","registration":"lean-report-inputs.json","scope":"scribe-content","projects":[]}
                """),
            RawRepositoryEntry.FromText("lean-report-inputs.json", """
                {"inspector_sources":{"include":[],"exclude":[]},"producer_scopes":{
                 "lean-report":{"include":[],"exclude":[]},"scribe-content":{"include":[],"exclude":[]}}}
                """),
            RawRepositoryEntry.FromText("Meta/engineering-projects.json", """{"version":1,"projects":[],"historical_projects":[],"rule_build_inputs":[]}"""));

        var baseline = Snapshot(RawRepositoryEntry.FromText(state, Record()));
        var annotation = Candidate(Record(annotations: ",\"axioms\":[]"));
        var changedState = RawChangeSet.Create([state]);
        var changedSourceAndState = RawChangeSet.Create([owner, state]);
        Assert.Equal<string>(["D5.Owner"], PullRequestLeanChecks.CreatePlan(root, annotation, changedState, baseline: baseline).Targets);
        string[] expanded = ["D5.Consumer", "D5.Owner"];
        Assert.Equal<string>(expanded, PullRequestLeanChecks.CreatePlan(root, annotation, changedSourceAndState, baseline: baseline).Targets);
        Assert.Equal<string>(expanded, PullRequestLeanChecks.CreatePlan(root, annotation, changedState).Targets);
        Assert.Equal<string>(expanded, PullRequestLeanChecks.CreatePlan(root, annotation, changedState, baseline: Snapshot()).Targets);
        Assert.Equal<string>(expanded, PullRequestLeanChecks.CreatePlan(root, Candidate(Record(replacementPin)), changedState, baseline: baseline).Targets);
        Assert.Equal<string>(expanded, PullRequestLeanChecks.CreatePlan(root, Candidate(Record(kind: "def")), changedState, baseline: baseline).Targets);
        Assert.Throws<FormatException>(() => PullRequestLeanChecks.CreatePlan(root, Candidate("{}\n"), changedState, baseline: baseline));
    }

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

        const string producer = "Meta/ReportProducers/lean-report.json";
        var declaration = RawRepositoryEntry.FromText(producer, JsonSerializer.Serialize(
            new { schema = "report-producer-scope-v2", registration = "lean-report-inputs.json", scope = "lean-report", projects = new[] { other } }));
        var changes = RawChangeSet.Create([project, other]);
        var scope = """{"producer_scopes":{"lean-report":{"include":[],"exclude":[]}},"inspector_sources":{"include":[],"exclude":[]}}""";
        IReadOnlySet<string> Inputs(string native)
        {
            var entry = RawRepositoryEntry.FromText(ReportProducerScope.InputManifest, native);
            var candidate = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
                SnapshotDecoder.Decode(RawRepositorySnapshot.Create([catalog, otherProject, declaration, entry]))).Snapshot;
            return ReportProducerScope.RegisteredInputs(candidate, producer, changes, "unused", new HashSet<string>(),
                null, "", "", null, engineeringProjectInventory: new HashSet<string> { project });
        }
        var selected = Inputs(scope);
        Assert.Contains(other, selected);
        Assert.DoesNotContain(project, selected);
        var independent = """{"producer_scopes":{"lean-report":{"include":[],"exclude":[]}},"inspector_sources":{"include":[{"pattern":"tools/StrataLint.Scribe/*.csproj","optional":false}],"exclude":[]}}""";
        Assert.Contains("no files after exclusions", Assert.Throws<InvalidDataException>(() => Inputs(independent)).Message);
    }

    [Theory]
    [InlineData("100644", "tools/Core/Core.csproj", true)]
    [InlineData("100755", "tools/Test/Test.csproj", true)]
    [InlineData("120000", "tools/Core/Core.csproj", false)]
    [InlineData("100644", "tools/../Core.csproj", false)]
    [InlineData("100644", "tools/Core/Core.cs", false)]
    public void EngineeringInventoryAuthenticatesOriginalProjectIdentities(string mode, string path, bool valid)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var line = $"{mode}\t{new string('1', 64)}\t{path}\n";
            var filename = Path.Combine(directory.FullName, "engineering-project-files.txt");
            File.WriteAllText(filename, line);
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(filename)));
            var binding = JsonSerializer.Serialize(new { schema = "engineering-project-inventory-v1", manifest_sha256 = hash });
            if (valid)
                Assert.Equal([path], PublishedLeanProject.ReadEngineeringInventory(directory.FullName, binding));
            else
                Assert.Throws<InvalidDataException>(() => PublishedLeanProject.ReadEngineeringInventory(directory.FullName, binding));
            File.AppendAllText(filename, line);
            Assert.Throws<InvalidDataException>(() => PublishedLeanProject.ReadEngineeringInventory(directory.FullName, binding));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReadsTheEngineeringInventoryRegisteredByEachSnapshot()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string currentPath = "tools/Core/Core.csproj";
            const string retiredPath = "tools/Retired/Retired.csproj";
            var current = $"100644\t{new string('1', 64)}\t{currentPath}\n";
            var previous = current + $"100644\t{new string('2', 64)}\t{retiredPath}\n";
            static string Declaration(string rows) => JsonSerializer.Serialize(new
            {
                schema = "engineering-project-inventory-v1",
                manifest_sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rows))),
            });
            File.WriteAllText(Path.Combine(directory.FullName, "engineering-project-files.txt"), current);
            var historical = Path.Combine(directory.FullName, "historical-engineering-project-files.txt");
            File.WriteAllText(historical, previous);
            Assert.Equal([currentPath], PublishedLeanProject.ReadEngineeringInventory(directory.FullName, Declaration(current)));
            Assert.Equal([currentPath, retiredPath], PublishedLeanProject.ReadEngineeringInventory(directory.FullName, Declaration(previous)).Order(StringComparer.Ordinal));
            File.WriteAllText(historical, current);
            Assert.Throws<InvalidDataException>(() => PublishedLeanProject.ReadEngineeringInventory(directory.FullName, Declaration(previous)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProvenanceUsesDigestThenDecodedFieldsBeforeOpeningTheAssembly()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "provenance.json");
            var os = OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "unsupported";
            var platform = os + "-" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var entry = RawRepositoryEntry.FromText(PublishedLeanProject.ManifestPath, JsonSerializer.Serialize(new
            {
                schema = "lean-managed-project-v1", provenance_sha256 = "registered",
                assembly_sha256 = new Dictionary<string, string> { [platform] = "unused" }
            }));
            var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
                SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]))).Snapshot;
            var calls = new List<string>();
            (int, byte[], byte[])? Reply(string operation, byte[] request)
            {
                calls.Add(operation);
                using var reader = new BinaryReader(new MemoryStream(request));
                string Field() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
                if (operation == "lean-digest")
                {
                    Assert.Equal("registered", Field());
                    Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))), Field());
                }
                else
                {
                    Assert.Equal("lean-origin", operation);
                    Assert.Equal("other.csproj", Field());
                    Assert.Equal("Ω\0", Field());
                    Assert.Equal("other source", Field());
                    Assert.Equal("", Field());
                }
                Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
                return (operation == "lean-digest" ? 0 : 1, [], []);
            }
            string Failure(PublishedLeanProject.RunVerifier verifier) =>
                Assert.Throws<InvalidDataException>(() => PublishedLeanProject.Read(snapshot, directory.FullName, verifier)).Message;

            File.WriteAllText(file, "{");
            Assert.EndsWith("provenance checksum does not match", Failure((_, _) => (1, [], [])));
            Assert.Contains("cannot read the installed Lean project", Failure(Reply));
            Assert.Equal(["lean-digest"], calls);
            calls.Clear();
            File.WriteAllText(file, """
                {"source":"other source","revision":null,"managed_project":"other.csproj","dotnet_sdk":"Ω\u0000"}
                """);
            Assert.EndsWith("published runtime does not identify the required Lean project", Failure(Reply));
            Assert.Equal(["lean-digest", "lean-origin"], calls);
            const string unavailable = "identity verifier unavailable or failed";
            Assert.EndsWith(unavailable, Failure((_, _) => null));
            Assert.EndsWith(unavailable, Failure((_, _) => (0, [1], [])));
            Assert.EndsWith(unavailable, Failure((_, _) => (1, [], [1])));
            Assert.EndsWith(unavailable, Failure((_, _) => (2, [], [])));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
    [InlineData(PublishedLeanProject.InspectorManifest)]
    [InlineData(PublishedLeanProject.InspectorModulesManifest)]
    [InlineData(PublishedLeanProject.EngineeringInventoryManifest)]
    [InlineData(PublishedLeanProject.ReportShellManifest)]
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InspectorImportsFollowTheEffectiveModuleSource(bool physical)
    {
        const string path = "tools/lean-inspector/Inspector.lean";
        string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var installed = Path.Combine(root.FullName, path);
            Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
            File.WriteAllText(installed, "import Released.Dependency");
            var listing = Encoding.UTF8.GetBytes(path + "\n");
            File.WriteAllBytes(Path.Combine(root.FullName, "runtime-files.txt"), listing);
            var row = path + "\0" + "100644" + "\0" + Hash(File.ReadAllBytes(installed)) + "\n";
            var registration = JsonSerializer.Serialize(new { schema = "inspector-report-inputs-v1",
                manifest_sha256 = Hash(listing), files_sha256 = Hash(Encoding.UTF8.GetBytes(row)) });
            var scope = JsonSerializer.Serialize(new { producer_scopes = new Dictionary<string, object> {
                ["lean-report"] = new { include = new[] { new { pattern = path, optional = false } }, exclude = Array.Empty<string>() }
            } });
            var entries = new List<RawRepositoryEntry> { RawRepositoryEntry.FromText(ReportProducerScope.InputManifest, scope) };
            if (physical) entries.Add(RawRepositoryEntry.FromText(path, "import Local.Dependency"));
            var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(RawRepositorySnapshot.Create(entries))).Snapshot;
            var modules = PublishedLeanProject.ReadInspectorFiles(snapshot, root.FullName, registration, new(StringComparer.Ordinal));
            var programs = new HashSet<string>(StringComparer.Ordinal);
            PullRequestLeanChecks.AddAffectedModules(modules, ["Released.Dependency"], [], programs, false);
            Assert.Equal(!physical, programs.Contains("Inspector"));
            programs.Clear();
            PullRequestLeanChecks.AddAffectedModules(modules, ["Local.Dependency"], [], programs, false);
            Assert.Equal(physical, programs.Contains("Inspector"));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ReportShellsRequireTheRegisteredWorkspaceProfile()
    {
        var snapshot = Snapshot(Asset, KatexSha256);
        const string binding = """{"schema":"report-shell-inputs-v1","provenance_sha256":"","files_sha256":""}""";
        var error = Assert.Throws<InvalidDataException>(() => PublishedLeanProject.ReadReportShellFiles(snapshot, null, binding));
        Assert.Contains(PublishedLeanProject.ReportWorkspaceProfile, error.Message);
    }

    [Theory]
    [InlineData("report-shell-inputs-v2", "[]")]
    [InlineData("report-shell-inputs-v1", "[\"tools/scripts/lean-report-pair.sh\"]")]
    public void AdditionalScriptsRequireTheirExplicitSchema(string schema, string extra)
    {
        var snapshot = Snapshot(Asset, KatexSha256);
        var binding = $$"""{"schema":"{{schema}}","provenance_sha256":"","files_sha256":"","additional_scripts":{{extra}}}""";
        var error = Assert.Throws<InvalidDataException>(() => PublishedLeanProject.ReadReportShellFiles(snapshot, null, binding));
        Assert.Contains("invalid report shell registration", error.Message);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PublishedInspectorModulesKeepBothNativeSourceRoles(bool interfaceOptional, bool dropInspector)
    {
        var includes = new List<object> { new { pattern = "tools/lean-inspector-interface/**/*.lean", optional = interfaceOptional } };
        if (!dropInspector) includes.Add(new { pattern = "tools/lean-inspector/**/*.lean", optional = true });
        var json = JsonSerializer.Serialize(new { inspector_sources = new { include = includes, exclude = new[] { "**/.lake/**" } } });
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(RawRepositorySnapshot.Create(
            [RawRepositoryEntry.FromText(ReportProducerScope.InputManifest, json)]))).Snapshot;
        var error = Assert.Throws<InvalidDataException>(() => ReportProducerScope.ValidateInspectorModules(snapshot,
            ["tools/lean-inspector-interface/Example.lean"]));
        Assert.Contains("original scope", error.Message);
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

    [Theory]
    [InlineData("b31252059b6b014e961068f4f8c4aeade5f30b7421be9db27de396622d62187b")]
    [InlineData("539805bc9be19ff551e8517d939cd57d470876e9eec43c1a31e1536937a2b45f")]
    public void ReadsThePrecedingHostRegistrationFromThePublishedCompilerDocuments(string previous)
    {
        var bound = PublishedScribeInputs.Read(Snapshot(Asset, KatexSha256, previous));
        Assert.Equal(67, bound.Count);
        Assert.Contains("tools/StrataLint.Scribe/Projection/PublishedLeanProject.cs", bound);
        Assert.Contains(Asset, bound);
    }

    [Fact]
    public void HistoricalReportUsesTheArchivedLockOnlyForItsExactRegistration()
    {
        const string path = "tools/StrataLint.Scribe/packages.lock.json";
        const string previous = "64a670f3a9fdcf1387a668a168bea56fe18b9812cb68319dc077fd8c8bf0d2c0";
        const string historical = """
        {
          "schema": "scribe-published-inputs-v1",
          "sources": [
            {
              "path": "tools/StrataLint.Scribe/Vendor/Katex/katex.min.js",
              "sha256": "e8d885505949f3a5f4abdd5dd0d53696bd1371ad26ffbf4f310dcd77c8cdae89"
            },
            {
              "path": "tools/StrataLint.Scribe/StrataLint.Scribe.csproj",
              "sha256": "aca159741d312312bd0d7ec58308b8e0a010666769c9091861bf645d79ef9600"
            },
            {
              "path": "tools/StrataLint.Scribe/packages.lock.json",
              "sha256": "64a670f3a9fdcf1387a668a168bea56fe18b9812cb68319dc077fd8c8bf0d2c0"
            }
          ],
          "compiled_project_sources_sha256": "539805bc9be19ff551e8517d939cd57d470876e9eec43c1a31e1536937a2b45f"
        }
        """ + "\n";
        static IReadOnlySet<string> Read(string json)
        {
            var entry = RawRepositoryEntry.FromText(PublishedScribeInputs.ManifestPath, json);
            var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
                SnapshotDecoder.Decode(RawRepositorySnapshot.Create([entry]))).Snapshot;
            return PublishedScribeInputs.Read(snapshot);
        }

        var current = Convert.ToHexStringLower(SHA256.HashData(
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ProducerInputs", "packages.lock.json"))));
        Assert.NotEqual(previous, current);
        var registered = Read(historical);
        Assert.Contains(path, registered);
        Assert.True(registered.SetEquals(Read(historical.Replace(previous, current, StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => Read(historical.TrimEnd()));
        Assert.Throws<InvalidDataException>(() => Read(historical.Replace(previous, new string('0', 64), StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => PublishedScribeInputs.Read(Snapshot(path, previous)));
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
