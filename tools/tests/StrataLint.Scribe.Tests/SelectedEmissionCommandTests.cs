using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace StrataLint.Scribe.Tests;

[Collection("Process environment")]
public sealed class SelectedEmissionCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessHelperWaitsBeforeReadingExitCode(bool captured)
    {
        var calls = new List<string>();
        using var output = new CapturePipe(calls);
        using var destination = new MemoryStream();
        var status = SelectedEmission.CaptureAndWait(captured ? output : null,
            captured ? destination : null, () => calls.Add("terminate"), timeout =>
            {
                Assert.Equal(Timeout.Infinite, timeout);
                Assert.False(output.Closed);
                Assert.Equal(captured ? output.Length : 0, output.Position);
                calls.Add("wait");
                return true;
            }, () =>
            {
                Assert.Equal("wait", calls[^1]);
                calls.Add("exit");
                return 37;
            });
        Assert.Equal(37, status);
        Assert.Equal(new[] { "wait", "exit" }, calls);
        Assert.Equal(captured ? output.Length : 0, destination.Length);
        Assert.True(destination.CanWrite);
    }

    [Fact]
    public void ProcessHelperClosesUnreadPipeAndTerminatesBeforeWaitingOnWriteFailure()
    {
        var calls = new List<string>();
        using var output = new CapturePipe(calls);
        var failure = new IOException("destination disk full");
        using var destination = new FailingCapture(failure);
        var error = Assert.Throws<IOException>(() => SelectedEmission.CaptureAndWait(output, destination,
            () =>
            {
                Assert.True(output.Closed);
                Assert.InRange(output.Position, 1, output.Length - 1);
                calls.Add("terminate");
            }, timeout =>
            {
                Assert.InRange(timeout, 1, 5000);
                Assert.Equal(new[] { "close", "terminate" }, calls);
                calls.Add("wait");
                return true;
            }, () => throw new InvalidOperationException("No exit code after capture failure.")));
        Assert.Same(failure, error);
        Assert.Equal(new[] { "close", "terminate", "wait" }, calls);
        Assert.True(destination.CanWrite);
    }

    [Theory]
    [InlineData("close")]
    [InlineData("terminate")]
    [InlineData("wait")]
    [InlineData("timeout")]
    public void ProcessHelperRetainsCaptureAndCleanupFailuresAndAttemptsEveryCleanupStep(string failedStep)
    {
        var calls = new List<string>();
        var original = new IOException("destination disk full");
        var cleanup = new IOException("cleanup failed: " + failedStep);
        // Dispose can report failure after closing the pipe; cleanup must still terminate and join.
        var output = new CapturePipe(calls, failedStep == "close" ? cleanup : null);
        using var destination = new FailingCapture(original);
        var error = Assert.Throws<AggregateException>(() => SelectedEmission.CaptureAndWait(output, destination,
            () =>
            {
                Assert.True(output.Closed);
                calls.Add("terminate");
                if (failedStep == "terminate") throw cleanup;
            }, timeout =>
            {
                Assert.InRange(timeout, 1, 5000);
                Assert.Equal(new[] { "close", "terminate" }, calls);
                calls.Add("wait");
                if (failedStep == "wait") throw cleanup;
                return failedStep != "timeout";
            }, () => throw new InvalidOperationException("No exit code after capture failure.")));
        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.Same(original, error.InnerExceptions[0]);
        if (failedStep == "timeout") Assert.IsType<TimeoutException>(error.InnerExceptions[1]);
        else Assert.Same(cleanup, error.InnerExceptions[1]);
        Assert.Equal(new[] { "close", "terminate", "wait" }, calls);
        Assert.True(destination.CanWrite);
    }

    [Fact]
    public void ProcessHelperPropagatesNormalWaitFailureWithoutReadingExitCode()
    {
        var failure = new InvalidOperationException("wait failed");
        var error = Assert.Throws<InvalidOperationException>(() => SelectedEmission.CaptureAndWait(null, null,
            () => throw new InvalidOperationException("Unexpected termination."),
            _ => throw failure, () => throw new InvalidOperationException("Unexpected exit code.")));
        Assert.Same(failure, error);
    }

    private sealed class FailingCapture(IOException failure) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw failure;
    }

    private sealed class CapturePipe(List<string> calls, Exception? closeFailure = null) : Stream
    {
        private long position;
        internal bool Closed { get; private set; }
        public override bool CanRead => !Closed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 32;
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Assert.False(Closed);
            var size = (int)Math.Min(Math.Min(count, 8), Length - position);
            Array.Fill(buffer, (byte)'x', offset, size);
            position += size;
            return size;
        }
        protected override void Dispose(bool disposing)
        {
            if (!Closed)
            {
                Closed = true;
                calls.Add("close");
                if (closeFailure is not null) throw closeFailure;
            }
            base.Dispose(disposing);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "chosen-base")]
    [InlineData(true, "ignored-base")]
    public void WaitsForSelectorBeforePreparingAndRetainsManifestUntilConsumerCompletes(bool supplied, string? revision)
    {
        using var fixture = new Commands(supplied, revision);
        Assert.Equal(0, fixture.Run());
        Assert.Equal(supplied ? ["test", "test", "dotnet", "make", "make", "consumer"]
            : ["git", "git", "dotnet", "make", "make", "consumer"], fixture.Calls);
        Assert.Equal(supplied, File.Exists(fixture.Manifest));
        Assert.Equal("", fixture.Error.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("D5.One\n\nD5.Two\n")]
    [InlineData("D5.Two\nD5.One\n")]
    [InlineData("D5.One\nD5.One\n")]
    [InlineData("D5.One D5.Two\n")]
    [InlineData("D5/One\n")]
    [InlineData("../Outside\n")]
    [InlineData("D5.One\0\n")]
    [InlineData("make: restored\nD5.One\n")]
    public void RejectsMalformedOrEmptySelectorOutputBeforeMake(string output)
    {
        using var fixture = new Commands();
        fixture.Selection = Encoding.UTF8.GetBytes(output);
        Assert.Equal(2, fixture.Run());
        Assert.DoesNotContain("make", fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
        Assert.NotEmpty(fixture.Error.ToString());
    }

    [Fact]
    public void RejectsInvalidUtf8BeforeMake()
    {
        using var fixture = new Commands();
        fixture.Selection = [0xff];
        Assert.Equal(2, fixture.Run());
        Assert.DoesNotContain("make", fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void StopsAtEachChildFailureAndCleansUpAfterItCompletes(int position)
    {
        using var fixture = new Commands();
        fixture.FailAt = position;
        Assert.Equal(37, fixture.Run());
        Assert.Equal(position + 1, fixture.Calls.Count);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(2, 127)]
    [InlineData(13, 126)]
    public void RejectsUnstartableSelectorBeforeMake(int nativeError, int expected)
    {
        using var fixture = new Commands();
        fixture.SpawnError = nativeError;
        Assert.Equal(expected, fixture.Run());
        Assert.DoesNotContain("make", fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RejectsNonregularOrUnreadableSuppliedManifest(int check)
    {
        using var fixture = new Commands(supplied: true);
        fixture.FailAt = check;
        Assert.Equal(2, fixture.Run());
        Assert.Equal(check + 1, fixture.Calls.Count);
        Assert.Contains("readable regular file", fixture.Error.ToString());
        Assert.True(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative config")]
    public void ResolvesLateBindingsAfterBothReportTargets(string? config)
    {
        using var fixture = new Commands(config: config, bindings: true);
        Assert.Equal(0, fixture.Run());
        Assert.Equal(["git", "git", "dotnet", "make", "make", "mise", "mise", "mise", "consumer"], fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void RejectsFailedBindingBeforeConsumer(int position)
    {
        using var fixture = new Commands(bindings: true);
        fixture.FailAt = position;
        Assert.Equal(37, fixture.Run());
        Assert.DoesNotContain("consumer", fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void RejectsRelativeInstalledBindingPaths(int position)
    {
        using var fixture = new Commands(bindings: true);
        fixture.InvalidPathAt = position;
        Assert.Throws<InvalidDataException>(() => fixture.Run());
        Assert.DoesNotContain("consumer", fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, true)]
    public void PreservesEachSuppliedBindingWhileResolvingOnlyMissingBindings(
        bool producer, bool manifest, bool inventory, bool renderer)
    {
        var root = Directory.CreateTempSubdirectory("scribe partial bindings ");
        try
        {
            var workspace = Directory.CreateDirectory(Path.Combine(root.FullName, "Meta", "scoped-report-workspace"));
            File.WriteAllText(Path.Combine(workspace.FullName, "mise.toml"), "");
            var consumer = new ProcessStartInfo("consumer");
            consumer.Environment.Clear();
            string[] names = ["STRATALINT_LEAN_PRODUCER_DLL", "TRURETURING_REG_MANIFEST",
                "TRURETURING_INTERFACE_INVENTORY", "SCRIBE_LEAN_INTERFACE_INVENTORY"];
            bool[] supplied = [producer, manifest, inventory, renderer];
            for (var index = 0; index < names.Length; index++)
                consumer.Environment[names[index]] = supplied[index] ? "explicit " + names[index] : "";
            var calls = new List<string>();
            int Execute(ProcessStartInfo command, Stream? stdout)
            {
                Assert.Equal("mise", command.FileName);
                Assert.Equal(root.FullName, command.WorkingDirectory);
                Assert.True(command.RedirectStandardOutput);
                Assert.False(command.RedirectStandardError);
                var args = command.ArgumentList;
                calls.Add(args[2] == "where" ? "producer" : args[3]);
                stdout!.Write(Encoding.UTF8.GetBytes(Path.Combine(root.FullName, calls[^1]) + "\n"));
                return 0;
            }
            Assert.Equal(0, SelectedEmission.BindReportConsumer(root.FullName, consumer, Execute));
            Assert.Equal((producer ? Array.Empty<string>() : ["producer"])
                .Concat(manifest ? [] : new[] { "trureturing-reg-manifest" })
                .Concat(inventory ? [] : new[] { "trureturing-interface-inventory" }), calls);
            for (var index = 0; index < names.Length; index++)
                if (supplied[index]) Assert.Equal("explicit " + names[index], consumer.Environment[names[index]]);
            if (!renderer) Assert.Equal(consumer.Environment[names[2]], consumer.Environment[names[3]]);
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class Commands : IDisposable
    {
        private static readonly string[] Variables = ["PATHS", "BASE", "TRURETURING_REG_CONFIG_DIR",
            "STRATALINT_LEAN_PRODUCER_DLL", "TRURETURING_REG_MANIFEST", "TRURETURING_INTERFACE_INVENTORY",
            "SCRIBE_LEAN_INTERFACE_INVENTORY", "SCRIBE_TEST_INHERITED"];
        private readonly Dictionary<string, string?> previous = Variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("scribe command boundary ");
        private readonly bool supplied;
        private readonly bool bindings;
        private readonly string? revision;
        private readonly string config;
        private bool selected;
        internal List<string> Calls { get; } = [];
        internal StringWriter Error { get; } = new();
        internal string Manifest { get; private set; } = "";
        internal int? FailAt { get; set; }
        internal int? SpawnError { get; set; }
        internal int? InvalidPathAt { get; set; }
        internal byte[] Selection { get; set; } = Encoding.UTF8.GetBytes("D5.One\r\nD5.Two\r\n");

        internal Commands(bool supplied = false, string? revision = null, string? config = null, bool bindings = false)
        {
            this.supplied = supplied; this.revision = revision; this.bindings = bindings;
            this.config = config is null ? Path.Combine(root.FullName, ".config", "mise", "conf.d") : Path.Combine(root.FullName, config);
            foreach (var name in Variables) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable("BASE", revision);
            Environment.SetEnvironmentVariable("TRURETURING_REG_CONFIG_DIR", config);
            Environment.SetEnvironmentVariable("SCRIBE_TEST_INHERITED", "inherited value");
            if (supplied)
            {
                Manifest = Path.Combine(root.FullName, "chosen paths.nul");
                File.WriteAllText(Manifest, "Blueprint/selected scope.scribe.cs\0");
                Environment.SetEnvironmentVariable("PATHS", "chosen paths.nul");
            }
            if (bindings)
            {
                var workspace = Directory.CreateDirectory(Path.Combine(root.FullName, "Meta", "scoped-report-workspace"));
                File.WriteAllText(Path.Combine(workspace.FullName, "mise.toml"), "");
            }
            else
            {
                Environment.SetEnvironmentVariable("STRATALINT_LEAN_PRODUCER_DLL", "explicit producer");
                Environment.SetEnvironmentVariable("TRURETURING_REG_MANIFEST", "explicit manifest");
                Environment.SetEnvironmentVariable("TRURETURING_INTERFACE_INVENTORY", "explicit inventory");
                Environment.SetEnvironmentVariable("SCRIBE_LEAN_INTERFACE_INVENTORY", "explicit renderer inventory");
            }
        }

        internal int Run() => SelectedEmission.Run(root.FullName, Error, Execute);

        private int Execute(ProcessStartInfo start, Stream? output)
        {
            Assert.Equal(root.FullName, start.WorkingDirectory);
            Assert.False(start.UseShellExecute);
            Assert.False(start.RedirectStandardError);
            Assert.False(start.RedirectStandardInput);
            Assert.Equal(output is not null, start.RedirectStandardOutput);
            Assert.Equal("inherited value", start.Environment["SCRIBE_TEST_INHERITED"]);
            var args = start.ArgumentList.ToArray();
            var program = start.FileName.EndsWith("report-consumer.sh", StringComparison.Ordinal) ? "consumer" : start.FileName;
            var position = Calls.Count;
            Calls.Add(program);
            if (program == "git")
            {
                if (position == 0)
                {
                    Assert.Equal(["diff", "--name-only", "-z", revision ?? "origin/dev", "--"], args);
                    Manifest = Assert.IsType<FileStream>(output).Name;
                }
                else Assert.Equal(["ls-files", "--others", "--exclude-standard", "-z"], args);
                output!.Write(Encoding.UTF8.GetBytes(position == 0 ? "Blueprint/selected scope.scribe.cs\0" : "README.md\0"));
            }
            else if (program == "test")
                Assert.Equal([position == 0 ? "-f" : "-r", Manifest], args);
            else
            {
                Assert.True(File.Exists(Manifest));
                if (program == "dotnet")
                {
                    Assert.Equal([typeof(ScribeCli).Assembly.Location, "lean-inputs", "--paths-from", Manifest], args);
                    Assert.Equal(supplied ? "Blueprint/selected scope.scribe.cs\0" : "Blueprint/selected scope.scribe.cs\0README.md\0", File.ReadAllText(Manifest));
                    if (SpawnError is { } code) throw new Win32Exception(code);
                    output!.Write(Selection);
                    selected = true;
                }
                else
                {
                    Assert.True(selected);
                    if (program == "make")
                    {
                        Assert.Equal([position == 3 ? "lean-report-prepare" : "lean-report-scoped", "LEAN_TARGETS=D5.One D5.Two"], args);
                    }
                    else if (program == "mise")
                    {
                        var workspace = Path.Combine(root.FullName, "Meta", "scoped-report-workspace");
                        Assert.Equal(position == 5 ? ["-C", workspace, "where", "http:trureturing-compiled-judge-runtime"]
                            : ["-C", config, "which", position == 6 ? "trureturing-reg-manifest" : "trureturing-interface-inventory", "--tool", "http:trureturing-interface-inventory"], args);
                        if (position > 5)
                        {
                            Assert.Equal("reg-interface.toml", start.Environment["MISE_OVERRIDE_CONFIG_FILENAMES"]);
                            Assert.Equal(Path.GetDirectoryName(config), start.Environment["MISE_CEILING_PATHS"]);
                        }
                        output!.Write(Encoding.UTF8.GetBytes(position == InvalidPathAt ? "relative/path\n"
                            : Path.Combine(root.FullName, position == 5 ? "package" : position == 6 ? "manifest" : "inventory") + "\r\n"));
                    }
                    else
                    {
                        Assert.Equal("consumer", program);
                        Assert.Equal(Path.Combine(root.FullName, "tools/scripts/report/report-consumer.sh"), start.FileName);
                        Assert.Equal(["--role", "scribe-consumer", "--report", Path.Combine(root.FullName, ".lake/build/stratalint/scoped-lean-report.json"),
                            "--targets", "D5.One D5.Two", "--", "dotnet", typeof(ScribeCli).Assembly.Location, "emit", "--paths-from", Manifest, "--scoped"], args);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "package", "managed", "StrataLint.Lean.dll") : "explicit producer", start.Environment["STRATALINT_LEAN_PRODUCER_DLL"]);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "manifest") : "explicit manifest", start.Environment["TRURETURING_REG_MANIFEST"]);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "inventory") : "explicit inventory", start.Environment["TRURETURING_INTERFACE_INVENTORY"]);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "inventory") : "explicit renderer inventory", start.Environment["SCRIBE_LEAN_INTERFACE_INVENTORY"]);
                    }
                }
            }
            // Returning from this boundary represents a drained and exited child.
            return position == FailAt ? 37 : 0;
        }

        public void Dispose()
        {
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
            root.Delete(recursive: true);
            Error.Dispose();
        }
    }
}
