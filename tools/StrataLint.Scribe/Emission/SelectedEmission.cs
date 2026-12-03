using System.ComponentModel;
using System.Diagnostics;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class SelectedEmission
{
    internal static int Run(string root, TextWriter error)
    {
        var manifest = Environment.GetEnvironmentVariable("PATHS");
        DirectoryInfo? scratch = null;
        try
        {
            if (string.IsNullOrEmpty(manifest))
            {
                scratch = Directory.CreateTempSubdirectory("scribe-paths.");
                manifest = Path.Combine(scratch.FullName, "paths");
                var revision = Environment.GetEnvironmentVariable("BASE");
                using var paths = File.Create(manifest);
                var status = RunChild(root, "git", ["diff", "--name-only", "-z",
                    string.IsNullOrEmpty(revision) ? "origin/dev" : revision, "--"], paths);
                if (status != 0) return status;
                status = RunChild(root, "git", ["ls-files", "--others", "--exclude-standard", "-z"], paths);
                if (status != 0) return status;
            }
            else
            {
                manifest = Path.GetFullPath(manifest, root);
                // POSIX test also rejects FIFOs before an attempted read could block.
                if (RunChild(root, "test", ["-f", manifest]) != 0 || RunChild(root, "test", ["-r", manifest]) != 0)
                {
                    error.WriteLine("scribe: PATHS must be a readable regular file");
                    return 2;
                }
            }

            var changed = MarkdownFormulaScope.ParsePaths(File.ReadAllText(manifest));
            var targets = string.Join(' ', ScribeLeanInputs.Select(root, changed));
            if (targets.Length == 0)
            {
                error.WriteLine("scribe: Lean input scope is empty");
                return 2;
            }

            foreach (var target in new[] { "lean-report-prepare", "lean-report-scoped" })
            {
                var status = RunChild(root, "make", [target, "LEAN_TARGETS=" + targets]);
                if (status != 0) return status;
            }

            var consumer = Path.Combine(root, "tools/scripts/report/report-consumer.sh");
            var report = Path.Combine(root, ".lake/build/stratalint/scoped-lean-report.json");
            return RunChild(root, consumer, ["--role", "scribe-consumer", "--report", report, "--targets", targets,
                "--", "dotnet", typeof(ScribeCli).Assembly.Location, "emit", "--paths-from", manifest, "--scoped"]);
        }
        catch (Win32Exception exception)
        {
            error.WriteLine(exception.Message);
            return exception.NativeErrorCode == 2 ? 127 : 126;
        }
        finally
        {
            scratch?.Delete(recursive: true);
        }
    }

    private static int RunChild(string root, string program, string[] arguments, Stream? capture = null)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = capture is not null,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {program}.");
        if (capture is not null) child.StandardOutput.BaseStream.CopyTo(capture);
        child.WaitForExit();
        return child.ExitCode;
    }
}
