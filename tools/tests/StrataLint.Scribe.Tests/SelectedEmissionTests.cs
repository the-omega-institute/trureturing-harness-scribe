using System.Diagnostics;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class SelectedEmissionTests
{
    [Fact]
    public void ReadsScopedLeanInputsWithoutOpeningAnUnselectedToolsRelease()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var setup = Process.Start(new ProcessStartInfo("git", "init -q") { WorkingDirectory = root.FullName })!;
            setup.WaitForExit();
            Assert.Equal(0, setup.ExitCode);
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
            File.WriteAllText(binary, "#!/bin/sh\n[ \"$1\" = --ledger-sources ] && [ \"$2\" -ef . ] || { echo \"unexpected inventory arguments: $* from $PWD\" >&2; exit 2; }\ncat response.json\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var file = Path.Combine(root.FullName, "response.json");
            var row = """{"path":"PATH","bytes":[97,98]}""".Replace("PATH", source, StringComparison.Ordinal);
            File.WriteAllText(file, "[" + row + "]");
            var result = LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, binary);
            var entry = Assert.Single(result.Entries);
            Assert.Equal(source, entry.Path);
            Assert.Equal(new byte[] { 97, 98 }, entry.Bytes.ToArray());

            foreach (var invalid in new[] { "[]", "[" + row + "," + row + "]", "{}",
                "[" + row.Replace(source, "../outside.lean", StringComparison.Ordinal) + "]" })
            {
                File.WriteAllText(file, invalid);
                Assert.Throws<InvalidDataException>(() => LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, binary));
            }
            File.Delete(file);
            Assert.Throws<InvalidDataException>(() => LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, binary));
            var tracked = RawRepositorySnapshot.Create([], [new(source, "100644", "absent", null, null)]);
            var aggregate = RawRepositorySnapshot.Create([RawRepositoryEntry.FromText("Meta/tools-release.json", "{}")], []);
            foreach (var snapshot in new[] { tracked, aggregate })
                Assert.Same(snapshot, LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, snapshot, binary));
            Assert.Same(empty, LeanCompiledArtifactReports.WithDeclaredInterface(root.FullName, empty, null));
        }
        finally
        {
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
