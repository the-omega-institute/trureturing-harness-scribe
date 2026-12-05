using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using StrataLint.Engine;
using Xunit;

namespace StrataLint.Scribe.Tests;

internal sealed record TruthAssemblyFixture(
    string WorkingDirectory, string Root, string Commit, string Tree, string Report, string Pack, string PackDigest)
{
    private const string BlueprintGid = "D5/S3/Midline/GoldenSpectralMarker";
    private const string Toolchain = "leanprover/lean4:v4.24.0\n";
    private const string Manifest =
        "{\"packages\":[{\"name\":\"mathlib\",\"rev\":\"4444444444444444444444444444444444444444\"}],\"version\":\"1.1.0\"}\n";

    internal static TruthAssemblyFixture Create(
        string root, string repositoryRoot, bool annotatedFrozenState, bool pairedFrozenState)
    {
        var filesPath = Path.Combine(AppContext.BaseDirectory, "TruthAssembly", "fixture-filemap.toml");
        var fileMap = File.ReadAllText(filesPath);
        var blueprintSourcePath = $"Blueprint/{BlueprintGid}.scribe.cs";
        var blueprintProjectionPath = $"Blueprint/{BlueprintGid}.md";
        var formalPath = BlueprintGid + ".lean";
        var dependencyPath = "D5/S0/Carrier/Dependency.lean";
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["lean-toolchain"] = Toolchain,
            ["lakefile.toml"] = "[package]\nname = \"fixture\"\n",
            ["lake-manifest.json"] = Manifest,
            [formalPath] = File.ReadAllText(Path.Combine(repositoryRoot, formalPath), Encoding.UTF8),
            [dependencyPath] = "theorem dependency : True := by trivial\n",
            [blueprintSourcePath] = File.ReadAllText(
                Path.Combine(repositoryRoot, blueprintSourcePath), Encoding.UTF8),
            [blueprintProjectionPath] = File.ReadAllText(
                Path.Combine(repositoryRoot, blueprintProjectionPath), Encoding.UTF8),
            ["Golden/Projection/statement-projection-pilot-v1.json"] = File.ReadAllText(
                Path.Combine(
                    repositoryRoot,
                    "Golden/Projection/statement-projection-pilot-v1.json"),
                Encoding.UTF8),
            ["Golden/Projection/statement-projection-expansion-v1.json"] = File.ReadAllText(
                Path.Combine(
                    repositoryRoot,
                    "Golden/Projection/statement-projection-expansion-v1.json"),
                Encoding.UTF8),
            ["Meta/FILEMAP.toml"] = fileMap,
            ["Meta/Digestion/backfill/fixture-source/source.toml"] =
                "source_id = \"fixture-source\"\n"
                + "path = \"docs/fixture.md\"\n"
                + "atomizer = \"none\"\n"
                + "genre_registry_check = \"no-registry\"\n"
                + "unregistered_genres = []\n",
            ["docs/fixture.md"] = "# Fixture\n",
        };
        var reports = new Dictionary<string, LeanFileReport>(StringComparer.Ordinal)
        {
            [dependencyPath] = new(
                [],
                [Declaration("dependency")]),
            [formalPath] = new(
                ["D5.S0.Carrier.Dependency"],
                [Declaration("golden_spectral_marker")]),
        };
        if (annotatedFrozenState)
        {
            files[formalPath] = "import D5.S0.Carrier.Dependency\n" + files[formalPath];
            reports[formalPath] = reports[formalPath] with
            {
                Declarations = [.. reports[formalPath].Declarations,
                    Declaration("qualified"), Declaration("axiomatic"), Declaration("external"), Declaration("bare"),
                    Declaration("libraries_only"), Declaration("axioms_only"), Declaration("wrong_kind")],
            };
        }
        if (pairedFrozenState)
        {
            files[TetrahedronPath] = "theorem no_rational_bloch_tetrahedral_triangle : True := by trivial\n"
                + "theorem mixed : True := by trivial\ntheorem legacy : True := by trivial\n";
            reports[TetrahedronPath] = new([], [TetrahedronDeclaration(), Declaration("mixed"), Declaration("legacy")]);
        }
        var snapshotWithoutLedger = Decode(files);
        var report = LeanAxiomReport.Create(reports);
        var lean = Assert.IsType<LeanValidationOutcome.Accepted>(
            LeanClosureValidator.Validate(snapshotWithoutLedger, report)).Capability;
        var gitRoot = Path.Combine(root, "repository");
        Directory.CreateDirectory(gitRoot);
        Git(gitRoot, "init", "--quiet", "--object-format=sha1");
        WriteFiles(gitRoot, files);
        CommitAll(gitRoot, "fixture source");
        var states = LeanTruthStates.Resolve(snapshotWithoutLedger, lean);
        var adjacency = LeanImportAdjacency.Build(snapshotWithoutLedger, lean);
        var realCatalog = Assert.IsType<FrozenMaterialOutcome.Accepted>(
            FrozenContentAddress.Build(
                snapshotWithoutLedger,
                lean,
                states,
                adjacency)).Capability;
        foreach (var material in realCatalog.ClosedNodes)
        {
            var declarations = material.DeclarationStatementIds.Select(declaration =>
                new FrozenDeclaration(declaration.DeclarationNameKey, declaration.Kind)).ToImmutableArray();
            files[FrozenStatePath.FromModulePath(material.RepoPath).Value] =
                Encoding.UTF8.GetString(FrozenStateRecord.Encode(material.StatementId, declarations).AsSpan());
        }
        if (annotatedFrozenState)
        {
            var material = Assert.Single(realCatalog.ClosedNodes, node => node.RepoPath.Value == formalPath);
            FrozenDeclaration Annotation(string name, ImmutableArray<string>? libraries, ImmutableArray<string>? axioms,
                string kind = "theorem") => new(Declaration(name).NameKey, kind, libraries, axioms);
            var annotations = new[]
            {
                Annotation("qualified", ["OmegaInit", "OmegaMath"], []),
                Annotation("axiomatic", ["OmegaMath"], ["propext"]),
                Annotation("external", ["Mathlib", "OmegaMath"], []),
                Annotation("bare", [], []),
                Annotation("libraries_only", ["OmegaMath"], null),
                Annotation("axioms_only", null, []),
                Annotation("golden_spectral_marker", null, null),
                Annotation("wrong_kind", ["OmegaMath"], [], kind: "def"),
                Annotation("orphan", ["OmegaMath"], []),
            }.OrderBy(row => row.DeclarationNameKey, StringComparer.Ordinal).ToImmutableArray();
            files[FrozenStatePath.FromModulePath(material.RepoPath).Value] = Encoding.UTF8.GetString(
                FrozenStateRecord.Encode(material.StatementId, annotations).AsSpan());
        }
        if (pairedFrozenState)
        {
            var material = Assert.Single(realCatalog.ClosedNodes, node => node.RepoPath.Value == TetrahedronPath);
            var tetrahedron = TetrahedronDeclaration();
            var strictType = CanonicalStatementWriter.StatementTypeAddress("Omega rational Bloch triangle statement");
            var officialType = tetrahedron.StatementTypeAddress;
            var mixed = Declaration("mixed");
            var annotations = new[]
            {
                new FrozenDeclaration(tetrahedron.NameKey, tetrahedron.Kind, ["Init", "OmegaMath"], ["propext"],
                    new(tetrahedron.NameKey, tetrahedron.Kind, strictType, officialType, ["OmegaInit", "OmegaMath"], [])),
                new FrozenDeclaration(mixed.NameKey, mixed.Kind, ["Init", "Mathlib", "OmegaMathlib"], ["Classical.choice", "Quot.sound", "propext"],
                    new(mixed.NameKey, mixed.Kind, mixed.StatementTypeAddress, mixed.StatementTypeAddress, ["Mathlib", "OmegaMathlib"], ["propext"])),
                new FrozenDeclaration(Declaration("legacy").NameKey, "theorem", ["OmegaMath"], []),
            }.OrderBy(row => row.DeclarationNameKey, StringComparer.Ordinal).ToImmutableArray();
            files[FrozenStatePath.FromModulePath(material.RepoPath).Value] = Encoding.UTF8.GetString(
                FrozenStateRecord.Encode(material.StatementId, annotations).AsSpan());
        }
        WriteFiles(gitRoot, files.Where(static pair => FrozenStatePath.IsUnderRoot(pair.Key)));
        CommitAll(gitRoot, "fixture frozen state");
        var commit = Git(gitRoot, "rev-parse", "HEAD");
        var tree = Git(gitRoot, "rev-parse", "HEAD^{tree}");
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(GitRepositorySnapshotReader.ReadTrackedRevisionProjection(
                gitRoot, commit, static _ => true))).Snapshot;
        var reportPath = Path.Combine(root, "candidate-lean-report.json");
        RawLeanReportArtifact.WriteFile(reportPath, snapshot, report);

        File.WriteAllText(Path.Combine(gitRoot, formalPath),
            "-- mutable working tree bytes must be ignored\n" + files[formalPath], new UTF8Encoding(false));
        var packPath = Path.Combine(root, "resources.zip");
        var pack = ScribeResourcePack.Write(packPath, [DocumentDefinition.Create(
            ScribeDocument.Create(DefinitionDsl.Header(BlueprintGid, "Resource fixture"), Heading.Create("Resource fixture"),
                DefinitionDsl.Blocks(DefinitionDsl.Paragraph(DefinitionDsl.Text("Body")))), blueprintSourcePath)]);
        return new(root, gitRoot, commit, tree, reportPath, packPath, pack.TotalSha256);
    }

    private const string TetrahedronPath = "D5/S3/Quantum/AURICOmega/RationalBlochTetrahedron.lean";

    // Dependency arrays and declaration identity from the issue's official and pre-migration records.
    // The synthetic report uses distinct backend statement materials for the publication-path test.
    private static LeanDeclaration TetrahedronDeclaration() => new(
        "D5.S3.Quantum.AURICOmega.RationalBlochTetrahedron.no_rational_bloch_tetrahedral_triangle",
        "theorem", "Official rational Bloch triangle statement", ["propext"])
    {
        NameKey = "ns(ns(ns(ns(ns(ns(n0,2:D5),2:S3),7:Quantum),10:AURICOmega),24:RationalBlochTetrahedron),38:no_rational_bloch_tetrahedral_triangle)",
    };

    private static LeanDeclaration Declaration(string name) => new(
        name,
        "theorem",
        "True",
        ["propext", "Classical.choice", "Quot.sound"])
    {
        NameKey = $"ns(n0,{name.Length}:{name})",
        IncludeInStatement = true,
    };

    private static RepositorySnapshot Decode(IReadOnlyDictionary<string, string> files) =>
        Assert.IsType<SnapshotDecodeOutcome.Decoded>(
            SnapshotDecoder.Decode(RawSnapshot(files))).Snapshot;

    private static RawRepositorySnapshot RawSnapshot(IReadOnlyDictionary<string, string> files) =>
        RawRepositorySnapshot.Create(files.Select(static pair =>
            RawRepositoryEntry.FromText(pair.Key, pair.Value)));

    private static void WriteFiles(
        string repositoryRoot,
        IEnumerable<KeyValuePair<string, string>> files)
    {
        foreach (var (path, text) in files)
        {
            var destination = Path.Combine(repositoryRoot, path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, text, new UTF8Encoding(false));
        }
    }

    private static void CommitAll(string root, string message)
    {
        Git(root, "add", ".");
        Git(root, "commit", "--quiet", "-m", message);
    }

    private static string Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Truth Release Tests";
        start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "truth-release@example.invalid";
        start.Environment["GIT_AUTHOR_DATE"] = start.Environment["GIT_COMMITTER_DATE"] = "2026-08-23T00:00:00Z";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Git.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult().TrimEnd();
    }
}
