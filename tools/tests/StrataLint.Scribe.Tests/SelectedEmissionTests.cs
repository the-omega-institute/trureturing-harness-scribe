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
