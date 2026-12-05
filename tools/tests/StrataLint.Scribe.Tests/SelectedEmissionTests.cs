using System.Diagnostics;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class SelectedEmissionTests
{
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
