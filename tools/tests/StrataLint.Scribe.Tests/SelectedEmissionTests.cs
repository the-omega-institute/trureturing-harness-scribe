using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class SelectedEmissionTests
{
    [Fact]
    public void ReadsProtectedScopedReportWithThePublishedModuleDigest()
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
            File.WriteAllText(reportPath, scoped);
            var selectionPath = Path.Combine(root.FullName, "selection.json");
            File.WriteAllText(selectionPath, JsonSerializer.Serialize(new
            {
                schema = "lean-report-fact-selection-v1",
                rows = new Dictionary<string, string> { ["Trureturing"] = moduleDigest },
            }));
            Environment.SetEnvironmentVariable(variable, selectionPath);

            var scope = LeanReportScope.Create(snapshot, [RepoPath.CreateKnown(file)]);
            var report = RawLeanReportArtifact.ReadFileForScope(reportPath, scope, validateMaterials: true);
            Assert.Equal(material, report.Files.Single().Value.Declarations.Single().LoadTypeRepresentation());

            File.WriteAllText(reportPath, scoped.Replace("\"name\": \"probe\"", "\"name\": \"altered\"",
                StringComparison.Ordinal));
            Assert.Throws<FormatException>(() =>
                RawLeanReportArtifact.ReadFileForScope(reportPath, scope, validateMaterials: true));

            File.WriteAllText(reportPath, scoped);
            Environment.SetEnvironmentVariable(variable, null);
            Assert.Throws<FormatException>(() =>
                RawLeanReportArtifact.ReadFileForScope(reportPath, scope, validateMaterials: true));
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
