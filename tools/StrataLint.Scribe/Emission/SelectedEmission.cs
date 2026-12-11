using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class SelectedEmission
{
    internal static int Run(string root, TextWriter error,
        Func<ProcessStartInfo, Stream?, int>? execute = null)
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
                    string.IsNullOrEmpty(revision) ? "origin/dev" : revision, "--"], paths, execute);
                if (status != 0) return status;
                status = RunChild(root, "git", ["ls-files", "--others", "--exclude-standard", "-z"], paths, execute);
                if (status != 0) return status;
            }
            else
            {
                manifest = Path.GetFullPath(manifest, root);
                // POSIX test also rejects FIFOs before an attempted read could block.
                if (RunChild(root, "test", ["-f", manifest], execute: execute) != 0
                    || RunChild(root, "test", ["-r", manifest], execute: execute) != 0)
                {
                    error.WriteLine("scribe: PATHS must be a readable regular file");
                    return 2;
                }
            }

            using var selection = new MemoryStream();
            var selectorStatus = RunChild(root, "dotnet", [typeof(ScribeCli).Assembly.Location,
                "lean-inputs", "--paths-from", manifest], selection, execute);
            if (selectorStatus != 0) return selectorStatus;
            var modules = new List<string>();
            using var lines = new StringReader(new UTF8Encoding(false, true).GetString(selection.ToArray()));
            while (lines.ReadLine() is { } module)
            {
                if (!RepoPath.TryCreate(module.Replace('.', '/') + ".lean", out var path)
                    || !FrozenStatePath.IsCanonicalModulePath(path)
                    || LeanImportClosure.ModuleName(path) != module
                    || modules.Count != 0 && StringComparer.Ordinal.Compare(modules[^1], module) >= 0)
                {
                    error.WriteLine("scribe: lean-inputs returned invalid or unordered module lines");
                    return 2;
                }
                modules.Add(module);
            }
            var targets = string.Join(' ', modules);
            if (targets.Length == 0)
            {
                error.WriteLine("scribe: Lean input scope is empty");
                return 2;
            }

            foreach (var target in new[] { "lean-report-prepare", "lean-report-scoped" })
            {
                var status = RunChild(root, "make", [target, "LEAN_TARGETS=" + targets], execute: execute);
                if (status != 0) return status;
            }

            var consumer = Path.Combine(root, "tools/scripts/report/report-consumer.sh");
            var report = Path.Combine(root, ".lake/build/stratalint/scoped-lean-report.json");
            var invocation = StartInfo(root, consumer, ["--role", "scribe-consumer", "--report", report,
                "--targets", targets, "--", "dotnet", typeof(ScribeCli).Assembly.Location,
                "emit", "--paths-from", manifest, "--scoped"]);
            var bindings = BindReportConsumer(root, invocation, execute);
            return bindings == 0 ? Run(invocation, execute: execute) : bindings;
        }
        catch (Win32Exception exception)
        {
            error.WriteLine(exception.Message);
            return exception.NativeErrorCode == 2 ? 127 : 126;
        }
        catch (DecoderFallbackException exception)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
        finally
        {
            scratch?.Delete(recursive: true);
        }
    }

    // The nested report targets install both packages. The consumer starts later
    // and needs the same producer and Reg interface as the verified report.
    internal static int BindReportConsumer(string root, ProcessStartInfo consumer,
        Func<ProcessStartInfo, Stream?, int>? execute = null)
    {
        var workspace = Path.Combine(root, "Meta", "scoped-report-workspace");
        if (File.Exists(Path.Combine(root, "Meta", "tools-release.json"))
            || !File.Exists(Path.Combine(workspace, "mise.toml")))
            return 0;

        if (!HasBinding(consumer, "STRATALINT_LEAN_PRODUCER_DLL"))
        {
            var lookup = StartInfo(root, "mise", ["-C", workspace, "where", "http:trureturing-compiled-judge-runtime"]);
            var status = ReadPath(lookup, out var package, execute);
            if (status != 0) return status;
            consumer.Environment["STRATALINT_LEAN_PRODUCER_DLL"] = Path.Combine(package, "managed", "StrataLint.Lean.dll");
        }

        var selected = Environment.GetEnvironmentVariable("TRURETURING_REG_CONFIG_DIR");
        var config = string.IsNullOrEmpty(selected) ? Path.Combine(root, ".config", "mise", "conf.d")
            : Path.GetFullPath(selected, root);
        foreach (var (name, tool) in new[] {
            ("TRURETURING_REG_MANIFEST", "trureturing-reg-manifest"),
            ("TRURETURING_INTERFACE_INVENTORY", "trureturing-interface-inventory")
        })
        {
            if (HasBinding(consumer, name)) continue;
            var lookup = StartInfo(root, "mise", ["-C", config, "which", tool, "--tool", "http:trureturing-interface-inventory"]);
            lookup.Environment["MISE_OVERRIDE_CONFIG_FILENAMES"] = "reg-interface.toml";
            lookup.Environment["MISE_CEILING_PATHS"] = Path.GetDirectoryName(config);
            var status = ReadPath(lookup, out var binary, execute);
            if (status != 0) return status;
            consumer.Environment[name] = binary;
        }

        if (!HasBinding(consumer, "SCRIBE_LEAN_INTERFACE_INVENTORY"))
            consumer.Environment["SCRIBE_LEAN_INTERFACE_INVENTORY"] = consumer.Environment["TRURETURING_INTERFACE_INVENTORY"];
        return 0;
    }

    private static bool HasBinding(ProcessStartInfo command, string name) =>
        command.Environment.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value);

    private static int ReadPath(ProcessStartInfo command, out string path,
        Func<ProcessStartInfo, Stream?, int>? execute)
    {
        using var output = new MemoryStream();
        var status = Run(command, output, execute);
        path = Encoding.UTF8.GetString(output.ToArray()).TrimEnd('\r', '\n');
        if (status != 0) return status;
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("mise returned an invalid installed path: " + path);
        return 0;
    }

    private static ProcessStartInfo StartInfo(string root, string program, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = root, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static int RunChild(string root, string program, string[] arguments, Stream? capture = null,
        Func<ProcessStartInfo, Stream?, int>? execute = null) =>
        Run(StartInfo(root, program, arguments), capture, execute);

    private static int Run(ProcessStartInfo start, Stream? capture = null,
        Func<ProcessStartInfo, Stream?, int>? execute = null)
    {
        start.RedirectStandardOutput = capture is not null;
        if (execute is not null) return execute(start, capture);
        using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {start.FileName}.");
        return CaptureAndWait(capture is null ? null : child.StandardOutput.BaseStream, capture,
            () =>
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
            }, child.WaitForExit, () => child.ExitCode);
    }

    internal static int CaptureAndWait(Stream? output, Stream? capture, Action terminate,
        Func<int, bool> waitForExit, Func<int> exitCode)
    {
        try
        {
            if (output is not null) output.CopyTo(capture!);
        }
        catch (Exception captureError)
        {
            // A failed destination leaves stdout unread. Resolve that pipe and
            // stop the producer before joining; never hide the capture failure.
            var failures = new List<Exception> { captureError };
            try { output?.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            try { terminate(); }
            catch (Exception error) { failures.Add(error); }
            try
            {
                if (!waitForExit(5000))
                    failures.Add(new TimeoutException("Child did not exit within 5 seconds after capture failed."));
            }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count > 1)
                throw new AggregateException("Output capture and child cleanup failed.", failures);
            throw;
        }
        waitForExit(Timeout.Infinite);
        return exitCode();
    }
}
