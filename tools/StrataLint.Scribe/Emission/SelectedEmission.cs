using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class SelectedEmission
{
    internal static int Run(string root, TextWriter error,
        Func<ProcessStartInfo, Stream?, int>? execute = null,
        Func<ProcessStartInfo, Child>? startChild = null, Action<DirectoryInfo>? deleteScratch = null,
        CancellationToken captureCancellation = default)
    {
        if (startChild is not null && execute is not null)
            throw new ArgumentException("Choose one process boundary.");
        Exception? primary = null;
        var executeCommand = execute
            ?? ((start, capture) => RunProcess(start, capture, startChild ?? StartChild, captureCancellation));
        execute = (start, capture) =>
        {
            var status = executeCommand(start, capture);
            if (status != 0) primary = new CommandFailedException(start, status);
            return status;
        };
        var retainInput = false;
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

            using var selection = new LimitedCapture(SelectorOutputLimit);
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

            var report = FindReusableReport(root, modules);
            if (report is null)
            {
                foreach (var target in new[] { "lean-report-prepare", "lean-report-scoped" })
                {
                    var status = RunChild(root, "make", [target, "LEAN_TARGETS=" + targets], execute: execute);
                    if (status != 0) return status;
                }
                report = Path.Combine(root, ".lake/build/stratalint/scoped-lean-report.json");
            }

            var workspace = Path.Combine(root, "Meta", "scoped-report-workspace");
            if (!File.Exists(Path.Combine(root, "Meta", "tools-release.json"))
                && File.Exists(Path.Combine(workspace, "mise.toml"))
                && File.Exists(Path.Combine(root, "Meta", "scoped-report-verifier", "mise.toml")))
            {
                scratch ??= Directory.CreateTempSubdirectory("scribe-consumer.");
                return RunInstalledConsumer(root, workspace, scratch, report, targets, manifest, error, execute);
            }

            var consumer = Path.Combine(root, "tools/scripts/report/report-consumer.sh");
            var invocation = StartInfo(root, consumer, ["--role", "scribe-consumer", "--report", report,
                "--targets", targets, "--", "dotnet", typeof(ScribeCli).Assembly.Location,
                "emit", "--paths-from", manifest, "--scoped"]);
            var bindings = BindReportConsumer(root, invocation, execute);
            return bindings == 0 ? Run(invocation, execute: execute) : bindings;
        }
        catch (UnsettledChildException exception)
        {
            primary = exception;
            retainInput = true;
            exception.ProtectedInput = manifest;
            exception.RetainedDirectory = scratch?.FullName;
            throw;
        }
        catch (Win32Exception exception)
        {
            primary = exception;
            error.WriteLine(exception.Message);
            return exception.NativeErrorCode == 2 ? 127 : 126;
        }
        catch (DecoderFallbackException exception)
        {
            primary = exception;
            error.WriteLine(exception.Message);
            return 2;
        }
        catch (Exception exception)
        {
            primary = exception;
            throw;
        }
        finally
        {
            if (scratch is not null && !retainInput)
            {
                try
                {
                    if (deleteScratch is null) scratch.Delete(recursive: true);
                    else deleteScratch(scratch);
                }
                catch (Exception cleanup) when (primary is not null)
                {
                    throw new AggregateException("Emission and input cleanup failed.", primary, cleanup);
                }
            }
        }
    }

    // Use one private snapshot for the issued verifier and the supervised renderer.
    // Run retains scratch if either child outlives the caller's wait.
    private static int RunInstalledConsumer(string root, string workspace, DirectoryInfo scratch,
        string report, string targets, string manifest, TextWriter error, Func<ProcessStartInfo, Stream?, int> execute)
    {
        var snapshot = Path.Combine(scratch.CreateSubdirectory("bundle").FullName, Path.GetFileName(report));
        foreach (var suffix in new[] { "", ".sha256", ".input.attestation", ".provenance.json", ".materials.zip" })
        {
            var file = new FileInfo(report + suffix);
            if (!file.Exists || (suffix.Length == 0 && file.Length == 0))
            {
                error.WriteLine("scribe: incomplete scoped report at " + file.FullName);
                return 2;
            }
            file.CopyTo(snapshot + suffix);
        }

        var lookup = StartInfo(root, "mise", ["-C", workspace, "where", "http:trureturing-compiled-judge-runtime"]);
        var status = ReadPath(lookup, out var package, execute);
        if (status != 0) return status;
        var verifier = Path.Combine(package, "trureturing-compiled-judge-runtime");
        status = RunChild(root, verifier, ["--host-root", root, "verify-scoped", snapshot, targets], execute: execute);
        if (status != 0) return status;

        var supervisor = Path.Combine(package, "tools/scripts/report/report-supervisor.sh");
        var invocation = StartInfo(root, supervisor, ["--role", "scribe-consumer", "--", "dotnet",
            typeof(ScribeCli).Assembly.Location, "emit", "--paths-from", manifest, "--scoped"]);
        invocation.Environment["STRATALINT_LEAN_REPORT"] = snapshot;
        if (!HasBinding(invocation, "STRATALINT_LEAN_PRODUCER_DLL"))
            invocation.Environment["STRATALINT_LEAN_PRODUCER_DLL"] = Path.Combine(package, "managed", "StrataLint.Lean.dll");
        status = BindReportConsumer(root, invocation, execute);
        return status == 0 ? Run(invocation, execute: execute) : status;
    }

    private static string? FindReusableReport(string root, IReadOnlyList<string> modules)
    {
        var configured = Environment.GetEnvironmentVariable("STRATALINT_LEAN_REPORT");
        if (string.IsNullOrWhiteSpace(configured)) return null;

        // This sidecar only selects a candidate. The consumer verifies the bundle
        // snapshot against the independently selected live roots before rendering.
        try
        {
            var report = Path.GetFullPath(configured, root);
            var provenance = report + ".provenance.json";
            if (new FileInfo(report).Length == 0 || new FileInfo(provenance).Length == 0) return null;

            using var stream = File.OpenRead(provenance);
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var document = json.RootElement;
            if (document.ValueKind != JsonValueKind.Object
                || !document.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String
                || !schema.ValueEquals("stratalint-scoped-lean-report-provenance-v1")
                || !document.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Object
                || !inputs.TryGetProperty("schema", out var inputSchema) || inputSchema.ValueKind != JsonValueKind.String
                || !inputSchema.ValueEquals(RawLeanReportArtifact.ScopedSchema)
                || !inputs.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object
                || !scope.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Array)
                return null;

            var reportRoots = roots.EnumerateArray()
                .Select(static entry => entry.ValueKind == JsonValueKind.String ? entry.GetString() : null);
            return reportRoots.SequenceEqual(modules, StringComparer.Ordinal) ? report : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // The consumer needs the installed producer and Reg interface used to prepare the report.
    internal static int BindReportConsumer(string root, ProcessStartInfo consumer,
        Func<ProcessStartInfo, Stream?, int>? execute = null)
    {
        var admission = Path.Combine(root, "Meta", "current-admission");
        if (File.Exists(Path.Combine(admission, "mise.toml")) && !HasBinding(consumer, "SCRIBE_GIT_INVENTORY"))
        {
            var lookup = StartInfo(root, "mise", ["-C", admission, "where", "http:trureturing-admission"]);
            var status = ReadPath(lookup, out var package, execute);
            if (status != 0) return status;
            consumer.Environment["SCRIBE_GIT_INVENTORY"] = Path.Combine(package, "managed", "trureturing-engineering");
        }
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
        using var output = new LimitedCapture(PathOutputLimit);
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
        return RunProcess(start, capture, StartChild);
    }

    // Metadata is captured at launch, before an uncertain wait can discard it.
    // On unresolved settlement this object, including its real Process handle,
    // transfers to the exception recipient; Dispose is never treated as a join.
    // Exited is a success-only native exit notification, independent of Wait.
    internal sealed record Child(Stream? Output, Action Terminate, Func<int, bool> Wait,
        Func<int> ExitCode, Action Release, string Identity, Task Exited, Process? Process = null);

    internal sealed class CommandFailedException(ProcessStartInfo command, int status)
        : Exception($"Command {command.FileName} [{string.Join(", ", command.ArgumentList)}] in {command.WorkingDirectory} exited {status}.")
    {
        internal string Program { get; } = command.FileName;
        internal string[] Arguments { get; } = command.ArgumentList.ToArray();
        internal string WorkingDirectory { get; } = command.WorkingDirectory;
        internal int ExitStatus { get; } = status;
    }

    internal sealed class UnsettledChildException(Child child, Exception failure)
        : Exception($"Child settlement unknown; caller must recover {child.Identity} and retain its input.", failure)
    {
        internal Child Child { get; } = child;
        internal Task? PendingRead { get; } = failure.Data[PendingReadKey] as Task;
        internal string? ProtectedInput { get; set; }
        internal string? RetainedDirectory { get; set; }
    }

    private static Child StartChild(ProcessStartInfo start)
    {
        // Register the native completion channel before launch. Unlike a failed
        // WaitForExit call, this notification remains owned by the same Process.
        // It only completes successfully on Exited; it has no recovery deadline.
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.Exited += (_, _) => exited.TrySetResult();
        try
        {
            if (!process.Start()) throw new InvalidOperationException($"Could not start {start.FileName}.");
        }
        catch
        {
            process.Dispose();
            throw;
        }
        // PID plus the retained native handle identify this particular process.
        // StartTime may be unavailable; the retained handle still fixes identity.
        var identity = $"pid={process.Id}; launched-by={Environment.ProcessId}; command={start.FileName}; cwd={start.WorkingDirectory}";
        try { identity += $"; start-utc={process.StartTime.ToUniversalTime():O}"; }
        catch (Exception error) { identity += $"; start-time=unknown({error.Message})"; }
        return new Child(start.RedirectStandardOutput ? process.StandardOutput.BaseStream : null,
            () =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }, process.WaitForExit, () => process.ExitCode, process.Dispose, identity, exited.Task, process);
    }

    private static int RunProcess(ProcessStartInfo start, Stream? capture, Func<ProcessStartInfo, Child> launch,
        CancellationToken captureCancellation = default)
    {
        var child = launch(start);
        var settled = false;
        int status;
        try
        {
            status = CaptureAndWait(child.Output, capture, child.Terminate, child.Wait, child.ExitCode,
                value => settled = value, captureCancellation);
        }
        catch (Exception failure)
        {
            if (!settled) throw new UnsettledChildException(child, failure);
            try { child.Release(); }
            catch (Exception cleanup) { throw new AggregateException("Child operation and release failed.", failure, cleanup); }
            throw;
        }
        try { child.Release(); }
        catch (Exception cleanup) when (status != 0)
        {
            throw new AggregateException("Command failed and child release failed.",
                new CommandFailedException(start, status), cleanup);
        }
        return status;
    }

    // A selector emits module names, not report material. 1 MiB accommodates
    // over 10,000 names of 100 bytes; 16 KiB is the installed-path budget.
    // Both reject excess bytes before retention or decoding, never truncate.
    internal const int SelectorOutputLimit = 1024 * 1024;
    internal const int PathOutputLimit = 16 * 1024;
    private const string PendingReadKey = "scribe.unresolved-output-read";
    private sealed class LimitedCapture(int maximumBytes) : MemoryStream
    {
        private void Check(int count)
        {
            if (Length + count > maximumBytes)
                throw new InvalidDataException($"Captured output exceeded {maximumBytes} bytes.");
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }

    internal static int CaptureAndWait(Stream? output, Stream? capture, Action terminate,
        Func<int, bool> waitForExit, Func<int> exitCode, Action<bool>? settlement = null,
        CancellationToken cancellationToken = default)
    {
        Task<int>? pendingRead = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            if (output is not null)
            {
                var buffer = new byte[8192];
                while (true)
                {
                    // Bound the wait even when a native read ignores cancellation.
                    // Only this thread writes the destination, never the read task.
                    pendingRead = output.ReadAsync(buffer, deadline.Token).AsTask();
                    var count = pendingRead.WaitAsync(deadline.Token).GetAwaiter().GetResult();
                    pendingRead = null;
                    if (count == 0) break;
                    capture!.Write(buffer, 0, count);
                }
            }
            if (!waitForExit(Timeout.Infinite)) throw new TimeoutException("Child normal wait did not confirm exit.");
            settlement?.Invoke(true);
            return exitCode();
        }
        catch (Exception original)
        {
            var failures = new List<Exception> { original };
            using var settlementDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { output?.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            try { terminate(); }
            catch (Exception error) { failures.Add(error); }
            var exited = false;
            try
            {
                exited = waitForExit(5000);
                if (!exited) failures.Add(new TimeoutException("Child did not exit within 5 seconds after failure."));
            }
            catch (Exception error) { failures.Add(error); }
            if (pendingRead is not null)
            {
                try
                {
                    pendingRead.WaitAsync(settlementDeadline.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException error) when (!pendingRead.IsCompleted && settlementDeadline.IsCancellationRequested)
                { failures.Add(new TimeoutException("Output read did not settle within 5 seconds after failure.", error)); }
                catch (OperationCanceledException) when (original is OperationCanceledException && pendingRead.IsCanceled)
                { /* Both waits observed cancellation of this same read. */ }
                catch (Exception error) when (!ReferenceEquals(error, original)) { failures.Add(error); }
                catch (Exception) { /* The original read failure is already retained. */ }
            }
            var readEnded = pendingRead is null || pendingRead.IsCompleted;
            settlement?.Invoke(exited && readEnded);
            Exception failure = failures.Count > 1
                ? new AggregateException("Child operation and settlement failed.", failures) : original;
            if (!readEnded) failure.Data[PendingReadKey] = pendingRead;
            if (!ReferenceEquals(failure, original)) throw failure;
            throw;
        }
    }
}
