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

    [Theory]
    [InlineData("explicit", 2, "projection manifest has no declarations array")]
    [InlineData("untracked", 2, "projection manifest has no declarations array")]
    [InlineData("tracked", 2, "projection manifest has no declarations array")]
    [InlineData("ignored", 2, "Scribe Lean input scope is empty")]
    [InlineData("missing", 2, "PATHS must be a readable regular file")]
    [InlineData("bad-base", 128, "absent-revision")]
    public void SelectsPathsBeforeReadingLeanInputs(string scenario, int exit, string diagnostic)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Blueprint"));
            File.WriteAllText(Path.Combine(root.FullName, "global.json"), "{}");
            const string projection = "Golden/Projection/selected scope.json";
            var file = Path.Combine(root.FullName, projection);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "{}");
            void Git(params string[] arguments)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = root.FullName };
                foreach (var argument in arguments) start.ArgumentList.Add(argument);
                using var git = Process.Start(start)!;
                git.WaitForExit();
                Assert.Equal(0, git.ExitCode);
            }

            Git("init", "--quiet");
            if (scenario == "tracked") Git("add", projection);
            if (scenario == "ignored") File.WriteAllText(Path.Combine(root.FullName, ".gitignore"), projection + "\n");
            Git("-c", "user.name=Scribe", "-c", "user.email=scribe@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "--quiet", "-m", "fixture");
            Git("update-ref", "refs/remotes/origin/dev", "HEAD");
            if (scenario == "tracked") File.AppendAllText(file, "\n");

            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root.FullName, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
            start.ArgumentList.Add("emit-selected");
            start.Environment.Remove("PATHS");
            start.Environment.Remove("BASE");
            if (scenario is "explicit" or "missing")
            {
                start.Environment["PATHS"] = "chosen paths";
                start.Environment["BASE"] = "absent-revision";
                if (scenario == "explicit")
                    File.WriteAllText(Path.Combine(root.FullName, "chosen paths"), "README.md\0" + projection + "\0");
            }
            if (scenario == "bad-base") start.Environment["BASE"] = "absent-revision";

            using var child = Process.Start(start)!;
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Assert.Equal(exit, child.ExitCode);
            Assert.Contains(diagnostic, error, StringComparison.Ordinal);
        }
        finally { root.Delete(recursive: true); }
    }
}
