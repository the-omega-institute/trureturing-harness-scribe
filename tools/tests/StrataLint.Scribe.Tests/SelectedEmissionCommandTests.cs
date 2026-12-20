using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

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
    public void RejectsSelectorOverflowAtRunBoundaryBeforeValidationOrMake()
    {
        using var fixture = new Commands();
        fixture.Selection = new byte[1024 * 1024 + 1];
        Assert.Throws<InvalidDataException>(() => fixture.Run());
        Assert.DoesNotContain("make", fixture.Calls);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Fact]
    public void NormalWaitFailureAttemptsSettlement()
    {
        var failure = new IOException("normal wait failed");
        var waits = 0;
        var killed = false;
        var error = Assert.Throws<IOException>(() => SelectedEmission.CaptureAndWait(null, null,
            () => killed = true, _ => ++waits == 1 ? throw failure : true,
            () => throw new InvalidOperationException("No exit code after wait failure.")));
        Assert.Same(failure, error);
        Assert.True(killed);
        Assert.Equal(2, waits);
    }

    [Theory]
    [InlineData("overflow")]
    [InlineData("interruption")]
    [InlineData("normal-wait")]
    public void RunSettlesFailuresBeforeDeletingInput(string mode)
    {
        using var fixture = new Commands();
        var original = new IOException("normal wait failed");
        var mock = new ProcessMock(mode == "overflow"
            ? new MemoryStream(new byte[SelectedEmission.SelectorOutputLimit + 1])
            : mode == "interruption" ? new InterruptedPipe() : new MemoryStream("D5.One\n"u8.ToArray()));
        if (mode == "normal-wait") mock.NormalWaitFailure = original;
        var downstream = new List<string>();
        var error = Assert.ThrowsAny<Exception>(() => RunWithProcessMocks(fixture, mock, downstream));
        if (mode == "overflow") Assert.IsType<InvalidDataException>(error);
        else if (mode == "interruption") Assert.IsType<OperationCanceledException>(error);
        else Assert.Same(original, error);
        Assert.True(mock.Killed);
        Assert.Equal(1, mock.Releases);
        Assert.False(File.Exists(fixture.Manifest));
        Assert.Empty(downstream);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RunRetainsUnresolvedChildIdentityHandleAndActualInput(bool killFails, bool waitThrows)
    {
        using var fixture = new Commands();
        var mock = new ProcessMock(new InterruptedPipe()) { Settles = false,
            KillFailure = killFails ? new IOException("kill failed") : null,
            SettlementFailure = waitThrows ? new IOException("settlement wait failed") : null };
        var downstream = new List<string>();
        var deleted = false;
        var error = Assert.Throws<SelectedEmission.UnsettledChildException>(() =>
            RunWithProcessMocks(fixture, mock, downstream, _ => deleted = true));
        try
        {
            Assert.Same(mock.Child, error.Child);
            Assert.Contains("pid=731", error.Child.Identity);
            Assert.Contains("start-utc=", error.Child.Identity);
            Assert.Equal(fixture.Manifest, error.ProtectedInput);
            Assert.Equal(Path.GetDirectoryName(fixture.Manifest), error.RetainedDirectory);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.Contains("Blueprint/selected.scribe.cs", File.ReadAllText(fixture.Manifest));
            Assert.False(deleted);
            Assert.Equal(0, mock.Releases);
            Assert.True(mock.Killed);
            var failures = Assert.IsType<AggregateException>(error.InnerException).Flatten().InnerExceptions;
            Assert.Contains(failures, e => e is OperationCanceledException);
            Assert.Contains(failures, e => waitThrows ? ReferenceEquals(e, mock.SettlementFailure) : e is TimeoutException);
            if (killFails) Assert.Contains(mock.KillFailure!, failures);
            Assert.Empty(downstream);
            // Recipient explicitly recovers the retained owner, then releases input.
            mock.Settles = true;
            mock.SettlementFailure = null;
            Assert.True(error.Child.Wait(5000));
            error.Child.Release();
        }
        finally { Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true); }
    }

    [Fact]
    public void RunAggregatesOriginalKillReleaseAndInputDeletionFailures()
    {
        using var fixture = new Commands();
        var kill = new IOException("kill failed");
        var release = new IOException("release failed");
        var deletion = new IOException("input deletion failed");
        var mock = new ProcessMock(new InterruptedPipe()) { KillFailure = kill, ReleaseFailure = release };
        var downstream = new List<string>();
        var error = Assert.Throws<AggregateException>(() => RunWithProcessMocks(fixture, mock, downstream,
            _ => throw deletion));
        try
        {
            var failures = error.Flatten().InnerExceptions;
            Assert.Contains(failures, e => e is OperationCanceledException);
            Assert.Contains(kill, failures);
            Assert.Contains(release, failures);
            Assert.Contains(deletion, failures);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.Equal(1, mock.Releases);
            Assert.Empty(downstream);
        }
        finally { Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true); }
    }

    [Fact]
    public void RunNormalWaitFailureWithUnresolvedSettlementRetainsManifest()
    {
        using var fixture = new Commands();
        var original = new IOException("normal wait failed");
        var mock = new ProcessMock(new MemoryStream("D5.One\n"u8.ToArray()))
            { NormalWaitFailure = original, Settles = false };
        var error = Assert.Throws<SelectedEmission.UnsettledChildException>(() =>
            RunWithProcessMocks(fixture, mock, []));
        try
        {
            Assert.Contains(original, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.Equal(0, mock.Releases);
            Assert.True(mock.Killed);
            mock.Settles = true;
            Assert.True(error.Child.Wait(5000));
            error.Child.Release();
        }
        finally { Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true); }
    }

    [Fact]
    public void CancellableStalledReadEntersSettlementInsteadOfWaitingForEof()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        using var pipe = new StalledPipe();
        using var destination = new MemoryStream();
        var killed = false;
        Assert.ThrowsAny<OperationCanceledException>(() => SelectedEmission.CaptureAndWait(pipe, destination,
            () => killed = true, _ => true, () => 0, cancellationToken: cancellation.Token));
        Assert.True(killed);
        Assert.True(pipe.Closed);
    }

    [Fact]
    public async Task RunRetainsPendingNativeReadAndInputUntilRecipientRecovers()
    {
        using var fixture = new Commands();
        using var cancellation = new CancellationTokenSource();
        var pipe = new UncancellablePipe(cancellation.Cancel);
        var mock = new ProcessMock(pipe);
        try
        {
            var error = Assert.Throws<SelectedEmission.UnsettledChildException>(() =>
                RunWithProcessMocks(fixture, mock, [], cancellation: cancellation.Token));
            Assert.Same(pipe.PendingCompletion.Task, error.PendingRead);
            Assert.False(error.PendingRead!.IsCompleted);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.True(mock.Killed);
            Assert.Equal(0, mock.Releases);
            Assert.Contains(Assert.IsType<AggregateException>(error.InnerException).InnerExceptions,
                e => e is TimeoutException);
            pipe.PendingCompletion.SetResult(0);
            await error.PendingRead;
            Assert.True(error.Child.Wait(5000));
            error.Child.Release();
        }
        finally
        {
            pipe.PendingCompletion.TrySetResult(0);
            if (File.Exists(fixture.Manifest)) Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true);
        }
    }

    [Fact]
    public void NonzeroSelectorStatusSurvivesChildReleaseFailure()
    {
        using var fixture = new Commands();
        var release = new IOException("release failed after status 37");
        var selector = new ProcessMock(new MemoryStream()) { Status = 37, ReleaseFailure = release };
        var downstream = new List<string>();
        var error = Assert.Throws<AggregateException>(() => RunWithProcessMocks(fixture, selector, downstream));
        var failures = error.Flatten().InnerExceptions;
        var command = Assert.Single(failures.OfType<SelectedEmission.CommandFailedException>());
        Assert.Equal(37, command.ExitStatus);
        Assert.Equal("dotnet", command.Program);
        Assert.Equal(new[] { typeof(ScribeCli).Assembly.Location, "lean-inputs", "--paths-from", fixture.Manifest }, command.Arguments);
        Assert.Equal(fixture.Root, command.WorkingDirectory);
        Assert.Contains(release, failures);
        Assert.Equal(1, selector.Releases);
        Assert.False(File.Exists(fixture.Manifest));
        Assert.Empty(downstream);
    }

    [Theory]
    [InlineData("complete", 0)]
    [InlineData("incomplete", 2)]
    [InlineData("invalid", 19)]
    [InlineData("render-failed", 29)]
    public void StandaloneEmissionVerifiesTheSamePrivateSnapshotItRenders(string scenario, int expected)
    {
        using var fixture = new Commands(bindings: true);
        var profile = Directory.CreateDirectory(Path.Combine(fixture.Root, "Meta", "scoped-report-verifier"));
        File.WriteAllText(Path.Combine(profile.FullName, "mise.toml"), "");
        var package = Path.Combine(fixture.Root, "package");
        var report = fixture.ExpectedReport;
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        string[] suffixes = ["", ".sha256", ".input.attestation", ".provenance.json", ".materials.zip"];
        foreach (var suffix in suffixes)
            if (scenario != "incomplete" || suffix != ".input.attestation")
                File.WriteAllText(report + suffix, "original" + suffix);
        string? snapshot = null;
        var rendered = false;
        int Execute(ProcessStartInfo command, Stream? output)
        {
            Assert.Equal(fixture.Root, command.WorkingDirectory);
            if (command.FileName == "dotnet") output!.Write(fixture.Selection);
            if (command.FileName == "mise") output!.Write(Encoding.UTF8.GetBytes(package + "\n"));
            if (command.FileName is "dotnet" or "mise" or "git" or "make") return 0;
            if (command.FileName == Path.Combine(package, "trureturing-compiled-judge-runtime"))
            {
                snapshot = command.ArgumentList[3];
                Assert.NotEqual(report, snapshot);
                Assert.Equal(["--host-root", fixture.Root, "verify-scoped", snapshot, fixture.ExpectedTargets],
                    command.ArgumentList);
                foreach (var suffix in suffixes)
                {
                    Assert.Equal("original" + suffix, File.ReadAllText(snapshot + suffix));
                    File.WriteAllText(report + suffix, "changed");
                }
                return scenario == "invalid" ? 19 : 0;
            }
            Assert.Equal(Path.Combine(package, "tools/scripts/report/report-supervisor.sh"), command.FileName);
            Assert.Equal(["--role", "scribe-consumer", "--", "dotnet"], command.ArgumentList.Take(4));
            Assert.Equal("--scoped", command.ArgumentList[^1]);
            Assert.NotNull(snapshot);
            Assert.Equal(snapshot, command.Environment["STRATALINT_LEAN_REPORT"]);
            foreach (var suffix in suffixes)
                Assert.Equal("original" + suffix, File.ReadAllText(snapshot + suffix));
            rendered = true;
            return scenario == "render-failed" ? 29 : 0;
        }
        Assert.Equal(expected, SelectedEmission.Run(fixture.Root, fixture.Error, Execute));
        Assert.Equal(scenario != "incomplete", snapshot is not null);
        Assert.Equal(scenario is "complete" or "render-failed", rendered);
        Assert.False(File.Exists(snapshot));
    }

    [Theory]
    [InlineData(false, 0, "git")]
    [InlineData(false, 1, "git")]
    [InlineData(false, 2, "dotnet")]
    [InlineData(false, 3, "make")]
    [InlineData(false, 4, "make")]
    [InlineData(false, 5, "consumer")]
    [InlineData(true, 5, "mise")]
    [InlineData(true, 6, "mise")]
    [InlineData(true, 7, "mise")]
    public void NonzeroCommandStatusSurvivesScratchDeletionFailure(bool bindings, int position, string program)
    {
        using var fixture = new Commands(bindings: bindings) { FailAt = position };
        var deletion = new IOException("scratch deletion failed after status 37");
        var error = Assert.Throws<AggregateException>(() => fixture.Run(_ => throw deletion));
        try
        {
            var failures = error.Flatten().InnerExceptions;
            var command = Assert.Single(failures.OfType<SelectedEmission.CommandFailedException>());
            Assert.Equal(37, command.ExitStatus);
            Assert.Equal(program == "consumer" ? Path.Combine(fixture.Root, "tools/scripts/report/report-consumer.sh") : program,
                command.Program);
            Assert.NotEmpty(command.Arguments);
            Assert.Equal(fixture.Root, command.WorkingDirectory);
            Assert.Contains(deletion, failures);
            Assert.Equal(position + 1, fixture.Calls.Count);
            Assert.True(File.Exists(fixture.Manifest));
        }
        finally { Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualCliOwnsNativeExitAndReadUntilBothSettle(bool readFirst)
    {
        using var fixture = new Commands();
        using var cancellation = new CancellationTokenSource();
        var pipe = new UncancellablePipe(cancellation.Cancel);
        var selector = new ProcessMock(pipe) { Settles = false,
            SettlementFailure = new IOException("bounded wait unavailable") };
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deleted = false;
        var downstream = new List<string>();
        using var error = new RecoveryWriter(received);
        var run = Task.Run(() => RunWithProcessMocks(fixture, selector, downstream, directory =>
        {
            Assert.True(selector.ExitNotification.Task.IsCompletedSuccessfully);
            Assert.True(pipe.PendingCompletion.Task.IsCompleted);
            Assert.Equal(1, selector.Releases);
            directory.Delete(recursive: true);
            deleted = true;
        }, cancellation.Token, throughCli: true, error: error));
        try
        {
            await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(run.IsCompleted);
            Assert.False(deleted);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.Equal(0, selector.Releases);
            Assert.Contains(selector.Child.Identity, error.ToString());
            Assert.Contains(fixture.Manifest, error.ToString());
            if (readFirst) pipe.PendingCompletion.SetResult(0);
            else selector.ExitNotification.SetResult();
            Assert.False(run.IsCompleted);
            Assert.False(deleted);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.Equal(0, selector.Releases);
        }
        finally
        {
            // Release both mocked native notifications and always join the CLI.
            pipe.PendingCompletion.TrySetResult(0);
            selector.ExitNotification.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(15));
        }
        Assert.Equal(2, await run);
        Assert.True(deleted);
        Assert.False(File.Exists(fixture.Manifest));
        Assert.Equal(1, selector.Releases);
        Assert.Contains("bounded wait unavailable", error.ToString());
        Assert.Contains("Emission failed; CLI joined child and output read.", error.ToString());
        Assert.Empty(downstream);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ActualCliRetainsEveryFailureWhenFinalDiagnosticThrows(bool initialThrows, bool readFirst)
    {
        using var fixture = new Commands();
        var original = new IOException("original capture failure");
        var settlement = new IOException("native settlement failed");
        var readFailure = new IOException("pending read failed");
        var release = new IOException("child release failed");
        var deletion = new IOException("scratch deletion failed");
        var initialReport = new IOException("initial diagnostic failed");
        var finalReport = new IOException("final diagnostic failed");
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var child = new ProcessMock(null) { ReleaseFailure = release };
        // Supply the collected operation/settlement failure and pending-read handoff
        // at the mocked command boundary; exercise the actual CLI recovery owner.
        var retained = new AggregateException(original, settlement);
        retained.Data["scribe.unresolved-output-read"] = pending.Task;
        var recovery = new SelectedEmission.UnsettledChildException(child.Child, retained);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        using var error = new RecoveryWriter(received, value =>
        {
            if (value?.Contains("CLI retains recovery ownership", StringComparison.Ordinal) == true)
            {
                calls.Add("initial report");
                Assert.Equal(0, child.Releases);
                Assert.True(File.Exists(fixture.Manifest));
                if (initialThrows) throw initialReport;
            }
            else
            {
                Assert.True(child.ExitNotification.Task.IsCompletedSuccessfully);
                Assert.True(pending.Task.IsFaulted);
                Assert.Equal(1, child.Releases);
                Assert.Equal(new[] { "initial report", "delete" }, calls);
                calls.Add("final report");
                throw finalReport;
            }
        });
        var run = Task.Run(() => fixture.RunProcesses(start =>
        {
            if (start.FileName == "dotnet")
            {
                fixture.Manifest = start.ArgumentList[^1];
                throw recovery;
            }
            Assert.Equal("git", start.FileName);
            var output = new MemoryStream("Blueprint/selected.scribe.cs\0"u8.ToArray());
            return new SelectedEmission.Child(output, () => { }, _ => true, () => 0,
                output.Dispose, "mock settled git", Task.CompletedTask);
        }, directory =>
        {
            Assert.True(child.ExitNotification.Task.IsCompletedSuccessfully);
            Assert.True(pending.Task.IsFaulted);
            Assert.Equal(1, child.Releases);
            calls.Add("delete");
            throw deletion;
        }, default, throughCli: true, error: error));
        AggregateException propagated;
        try
        {
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(run.IsCompleted);
            Assert.Equal(0, child.Releases);
            if (readFirst) pending.SetException(readFailure);
            else child.ExitNotification.SetResult();
            Assert.False(run.IsCompleted);
            Assert.Equal(0, child.Releases);
        }
        finally
        {
            pending.TrySetException(readFailure);
            child.ExitNotification.TrySetResult();
            propagated = await Assert.ThrowsAsync<AggregateException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
            if (recovery.RetainedDirectory is { } directory) Directory.Delete(directory, true);
        }
        Assert.Same(retained, Assert.IsType<AggregateException>(propagated.InnerExceptions[0]).InnerExceptions[0]);
        Assert.Same(finalReport, propagated.InnerExceptions[1]);
        var failures = propagated.Flatten().InnerExceptions;
        foreach (var failure in new Exception[] { original, settlement, readFailure, release, deletion, finalReport })
            Assert.Single(failures, actual => ReferenceEquals(failure, actual));
        if (initialThrows) Assert.Single(failures, actual => ReferenceEquals(initialReport, actual));
        else Assert.DoesNotContain(initialReport, failures);
        Assert.Equal(initialThrows ? 7 : 6, failures.Count);
        Assert.Equal(new[] { "initial report", "delete", "final report" }, calls);
    }

    private sealed class RecoveryWriter(TaskCompletionSource received, Action<string?>? written = null) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value?.Contains("CLI retains recovery ownership", StringComparison.Ordinal) == true)
                received.TrySetResult();
            written?.Invoke(value);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    public void ActualCliPreservesNormalStatusAndSuccessfulCleanup(int status)
    {
        using var fixture = new Commands();
        var selector = new ProcessMock(new MemoryStream("D5.One\n"u8.ToArray())) { Status = status };
        var downstream = new List<string>();
        Assert.Equal(status, RunWithProcessMocks(fixture, selector, downstream, throughCli: true));
        Assert.Equal(1, selector.Releases);
        Assert.False(File.Exists(fixture.Manifest));
        Assert.Equal(status == 0 ? 3 : 0, downstream.Count);
        Assert.Empty(fixture.Error.ToString());
    }

    [Fact]
    public async Task ActualCliRetainsUncapturedConsumerAndPreservesRecoveryCleanupFailures()
    {
        using var fixture = new Commands();
        var selector = new ProcessMock(new MemoryStream("D5.One\n"u8.ToArray()));
        var release = new IOException("consumer release failed");
        var deletion = new IOException("retained input deletion failed");
        var consumer = new ProcessMock(null) { NormalWaitFailure = new IOException("consumer wait failed"),
            Settles = false, ReleaseFailure = release };
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var error = new RecoveryWriter(received);
        var run = Task.Run(() => RunWithProcessMocks(fixture, selector, [], directory =>
        {
            Assert.True(consumer.ExitNotification.Task.IsCompletedSuccessfully);
            Assert.Equal(1, consumer.Releases);
            throw deletion;
        }, consumer: consumer, throughCli: true, error: error));
        try
        {
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(run.IsCompleted);
            Assert.Equal(0, consumer.Releases);
            Assert.True(File.Exists(fixture.Manifest));
        }
        finally
        {
            consumer.ExitNotification.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            if (File.Exists(fixture.Manifest)) Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true);
        }
        Assert.Equal(2, await run);
        Assert.Contains("consumer wait failed", error.ToString());
        Assert.Contains(release.Message, error.ToString());
        Assert.Contains(deletion.Message, error.ToString());
        Assert.Equal(1, consumer.Releases);
    }

    private sealed class UncancellablePipe(Action cancel) : MemoryStream
    {
        internal TaskCompletionSource<int> PendingCompletion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancel();
            return new(PendingCompletion.Task);
        }
    }

    [Fact]
    public void RunSettlesMiseOverflowBeforeDeletingInput()
    {
        using var fixture = new Commands(bindings: true);
        var selector = new ProcessMock(new MemoryStream("D5.One\n"u8.ToArray()));
        var lookup = new ProcessMock(new MemoryStream(new byte[SelectedEmission.PathOutputLimit + 1]));
        var downstream = new List<string>();
        Assert.Throws<InvalidDataException>(() => RunWithProcessMocks(fixture, selector, downstream, lookup: lookup));
        Assert.Equal(new[] { "make", "make", "mise" }, downstream);
        Assert.True(lookup.Killed);
        Assert.Equal(1, lookup.Releases);
        Assert.Equal(1, selector.Releases);
        Assert.False(File.Exists(fixture.Manifest));
    }

    [Fact]
    public void RunRetainsInputWhenFinalUncapturedConsumerWaitCannotSettle()
    {
        using var fixture = new Commands();
        var selector = new ProcessMock(new MemoryStream("D5.One\n"u8.ToArray()));
        var original = new IOException("consumer wait failed");
        var consumer = new ProcessMock(null) { NormalWaitFailure = original, Settles = false };
        var downstream = new List<string>();
        var error = Assert.Throws<SelectedEmission.UnsettledChildException>(() =>
            RunWithProcessMocks(fixture, selector, downstream, consumer: consumer));
        try
        {
            Assert.Equal(3, downstream.Count);
            Assert.EndsWith("report-consumer.sh", downstream[^1]);
            Assert.True(File.Exists(fixture.Manifest));
            Assert.Equal(fixture.Manifest, error.ProtectedInput);
            Assert.Same(consumer.Child, error.Child);
            Assert.Contains(original, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions);
            Assert.True(consumer.Killed);
            Assert.Equal(0, consumer.Releases);
            Assert.Equal(1, selector.Releases);
            consumer.Settles = true;
            Assert.True(error.Child.Wait(5000));
            error.Child.Release();
        }
        finally { Directory.Delete(Path.GetDirectoryName(fixture.Manifest)!, true); }
    }

    private static int RunWithProcessMocks(Commands fixture, ProcessMock selector,
        List<string> downstream, Action<DirectoryInfo>? delete = null,
        CancellationToken cancellation = default, ProcessMock? lookup = null, ProcessMock? consumer = null,
        bool throughCli = false, TextWriter? error = null) => fixture.RunProcesses(start =>
        {
            if (start.FileName == "dotnet")
            {
                fixture.Manifest = start.ArgumentList[^1];
                Assert.True(File.Exists(fixture.Manifest));
                return selector.Child;
            }
            if (start.FileName != "git") downstream.Add(start.FileName);
            if (start.FileName == "mise" && lookup is not null) return lookup.Child;
            if (start.FileName.EndsWith("report-consumer.sh", StringComparison.Ordinal) && consumer is not null)
                return consumer.Child;
            var output = start.RedirectStandardOutput
                ? new MemoryStream("Blueprint/selected.scribe.cs\0"u8.ToArray()) : null;
            return new SelectedEmission.Child(output, () => { }, _ => true, () => 0,
                () => output?.Dispose(), "mock settled child", Task.CompletedTask);
        }, delete, cancellation, throughCli, error);

    private sealed class ProcessMock
    {
        internal bool Killed;
        internal bool Settles = true;
        internal int Releases;
        internal int Status;
        internal TaskCompletionSource ExitNotification { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Exception? NormalWaitFailure;
        internal Exception? KillFailure;
        internal Exception? SettlementFailure;
        internal Exception? ReleaseFailure;
        internal SelectedEmission.Child Child { get; }
        internal ProcessMock(Stream? output)
        {
            Child = new SelectedEmission.Child(output, () =>
            {
                Killed = true;
                if (KillFailure is not null) throw KillFailure;
            }, timeout =>
            {
                if (timeout == Timeout.Infinite)
                {
                    if (NormalWaitFailure is not null) throw NormalWaitFailure;
                    return true;
                }
                Assert.InRange(timeout, 1, 5000);
                if (SettlementFailure is not null) throw SettlementFailure;
                return Settles;
            }, () => Status, () =>
            {
                Releases++;
                output?.Dispose();
                if (ReleaseFailure is not null) throw ReleaseFailure;
            }, "pid=731; start-utc=2026-12-11T22:42:48Z; owner=test", ExitNotification.Task);
        }
    }

    private sealed class InterruptedPipe : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(new OperationCanceledException("capture interrupted"));
    }

    private sealed class StalledPipe : MemoryStream
    {
        internal bool Closed;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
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
    [InlineData(false, null, null)]
    [InlineData(false, "chosen-base", null)]
    [InlineData(true, "ignored-base", null)]
    [InlineData(true, "ignored-base", " ")]
    public void WaitsForSelectorBeforePreparingAndRetainsManifestUntilConsumerCompletes(
        bool supplied, string? revision, string? report)
    {
        using var fixture = new Commands(supplied, revision);
        Environment.SetEnvironmentVariable("STRATALINT_LEAN_REPORT", report);
        Assert.Equal(0, fixture.Run());
        Assert.Equal(supplied ? ["test", "test", "dotnet", "make", "make", "consumer"]
            : ["git", "git", "dotnet", "make", "make", "consumer"], fixture.Calls);
        Assert.Equal(supplied, File.Exists(fixture.Manifest));
        Assert.Equal("", fixture.Error.ToString());
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 24)] // The consumer rejects stale bytes.
    [InlineData(false, 47)] // The renderer fails after verification.
    public void SendsMatchingReportAndLiveScopeToConsumerWithoutProducing(bool absolute, int status)
    {
        const string module = "D5.S3.Combinatorics.Graph.Graphon.MacroscopicCuts";
        using var fixture = new Commands(supplied: true);
        fixture.Selection = Encoding.UTF8.GetBytes(module + "\n");
        fixture.ExpectedTargets = module;
        fixture.ExpectedReport = fixture.SupplyReport(ScopedProvenance([module]), absolute);
        fixture.ConsumerStatus = status;

        Assert.Equal(status, fixture.Run());
        Assert.Equal(["test", "test", "dotnet", "consumer"], fixture.Calls);
        Assert.True(File.Exists(fixture.Manifest));
    }

    [Fact]
    public void ProducesForBothAnchorRootsWhenDepositListsOnlyResult()
    {
        const string defs = "D5.S3.Combinatorics.Graph.MultipartiteCHS.Defs";
        const string result = "D5.S3.Combinatorics.Graph.MultipartiteCHS.Result";
        using var fixture = new Commands(supplied: true,
            selectedPath: "D5/S3/Combinatorics/Graph/MultipartiteCHS/Result.lean");
        fixture.Selection = Encoding.UTF8.GetBytes($"{defs}\n{result}\n");
        fixture.ExpectedTargets = $"{defs} {result}";
        fixture.SupplyReport(ScopedProvenance([result], [defs, result]));

        Assert.Equal(0, fixture.Run());
        Assert.Equal(["test", "test", "dotnet", "make", "make", "consumer"], fixture.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{"schema":"stratalint-scoped-lean-report-provenance-v0","inputs":{"schema":"stratalint-scoped-lean-report-v2","scope":{"roots":["D5.One","D5.Two"]}}}""")]
    [InlineData("""{"schema":"stratalint-scoped-lean-report-provenance-v1","inputs":{"schema":"stratalint-scoped-lean-report-v2","scope":{"roots":"D5.One D5.Two"}}}""")]
    public void ProducesWhenRequestedProvenanceCannotSupplyExactRoots(string? provenance)
    {
        using var fixture = new Commands(supplied: true);
        fixture.SupplyReport(provenance);
        Assert.Equal(0, fixture.Run());
        Assert.Equal(["test", "test", "dotnet", "make", "make", "consumer"], fixture.Calls);
    }

    [Fact]
    public void ProducesWhenMatchingProvenanceHasNoReport()
    {
        using var fixture = new Commands(supplied: true);
        fixture.SupplyReport(ScopedProvenance(["D5.One", "D5.Two"]), reportExists: false);
        Assert.Equal(0, fixture.Run());
        Assert.Equal(["test", "test", "dotnet", "make", "make", "consumer"], fixture.Calls);
    }

    private static string ScopedProvenance(string[] roots, string[]? dependencies = null) =>
        JsonSerializer.Serialize(new
        {
            schema = "stratalint-scoped-lean-report-provenance-v1",
            inputs = new
            {
                schema = "stratalint-scoped-lean-report-v2",
                scope = new { roots, dependencies = (dependencies ?? roots).Select(module => new { module }) }
            }
        });

    [Theory]
    [InlineData("", null)]
    [InlineData("", "delivery report.json")]
    [InlineData("\n", null)]
    [InlineData("D5.One\n\nD5.Two\n", null)]
    [InlineData("D5.Two\nD5.One\n", null)]
    [InlineData("D5.One\nD5.One\n", null)]
    [InlineData("D5.One D5.Two\n", null)]
    [InlineData("D5/One\n", null)]
    [InlineData("../Outside\n", null)]
    [InlineData("D5.One\0\n", null)]
    [InlineData("make: restored\nD5.One\n", null)]
    public void RejectsMalformedOrEmptySelectorOutputBeforeReportUse(string output, string? report)
    {
        using var fixture = new Commands();
        Environment.SetEnvironmentVariable("STRATALINT_LEAN_REPORT", report);
        fixture.Selection = Encoding.UTF8.GetBytes(output);
        Assert.Equal(2, fixture.Run());
        Assert.Equal(["git", "git", "dotnet"], fixture.Calls);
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
            "SCRIBE_LEAN_INTERFACE_INVENTORY", "STRATALINT_LEAN_REPORT", "SCRIBE_TEST_INHERITED"];
        private readonly Dictionary<string, string?> previous = Variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("scribe command boundary ");
        private readonly bool supplied;
        private readonly bool bindings;
        private readonly string? revision;
        private readonly string config;
        private readonly string selectedPath;
        private bool selected;
        internal List<string> Calls { get; } = [];
        internal StringWriter Error { get; } = new();
        internal string Manifest { get; set; } = "";
        internal string ExpectedReport { get; set; }
        internal string ExpectedTargets { get; set; } = "D5.One D5.Two";
        internal int ConsumerStatus { get; set; }
        internal int? FailAt { get; set; }
        internal int? SpawnError { get; set; }
        internal int? InvalidPathAt { get; set; }
        internal byte[] Selection { get; set; } = Encoding.UTF8.GetBytes("D5.One\r\nD5.Two\r\n");
        internal string Root => root.FullName;

        internal Commands(bool supplied = false, string? revision = null, string? config = null, bool bindings = false,
            string selectedPath = "Blueprint/selected scope.scribe.cs")
        {
            this.supplied = supplied; this.revision = revision; this.bindings = bindings;
            this.selectedPath = selectedPath;
            this.config = config is null ? Path.Combine(root.FullName, ".config", "mise", "conf.d") : Path.Combine(root.FullName, config);
            ExpectedReport = Path.Combine(root.FullName, ".lake/build/stratalint/scoped-lean-report.json");
            File.WriteAllText(Path.Combine(root.FullName, "global.json"), "{}");
            Directory.CreateDirectory(Path.Combine(root.FullName, "Blueprint"));
            foreach (var name in Variables) Environment.SetEnvironmentVariable(name, null);
            Environment.SetEnvironmentVariable("BASE", revision);
            Environment.SetEnvironmentVariable("TRURETURING_REG_CONFIG_DIR", config);
            Environment.SetEnvironmentVariable("SCRIBE_TEST_INHERITED", "inherited value");
            if (supplied)
            {
                Manifest = Path.Combine(root.FullName, "chosen paths.nul");
                File.WriteAllText(Manifest, selectedPath + "\0");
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

        internal string SupplyReport(string? provenance, bool absolute = false, bool reportExists = true)
        {
            var relative = Path.Combine(".lake", "delivery report.json");
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (reportExists) File.WriteAllText(path, "report fixture");
            if (provenance is not null) File.WriteAllText(path + ".provenance.json", provenance);
            Environment.SetEnvironmentVariable("STRATALINT_LEAN_REPORT", absolute ? path : relative);
            return path;
        }

        internal int RunProcesses(Func<ProcessStartInfo, SelectedEmission.Child> start, Action<DirectoryInfo>? delete,
            CancellationToken cancellation, bool throughCli, TextWriter? error) => throughCli
            ? ScribeCli.Run(["emit-selected"], root.FullName, TextWriter.Null, error ?? Error, input: null,
                startChild: start, deleteScratch: delete, captureCancellation: cancellation)
            : SelectedEmission.Run(root.FullName, error ?? Error,
                startChild: start, deleteScratch: delete, captureCancellation: cancellation);

        internal int Run(Action<DirectoryInfo>? delete = null) => SelectedEmission.Run(root.FullName, Error, Execute,
            deleteScratch: delete);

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
                    Assert.Equal(supplied ? selectedPath + "\0" : "Blueprint/selected scope.scribe.cs\0README.md\0",
                        File.ReadAllText(Manifest));
                    if (SpawnError is { } code) throw new Win32Exception(code);
                    output!.Write(Selection);
                    selected = true;
                }
                else
                {
                    Assert.True(selected);
                    if (program == "make")
                    {
                        Assert.Equal([position == 3 ? "lean-report-prepare" : "lean-report-scoped",
                            "LEAN_TARGETS=" + ExpectedTargets], args);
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
                        Assert.Equal(["--role", "scribe-consumer", "--report", ExpectedReport,
                            "--targets", ExpectedTargets, "--", "dotnet", typeof(ScribeCli).Assembly.Location, "emit", "--paths-from", Manifest, "--scoped"], args);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "package", "managed", "StrataLint.Lean.dll") : "explicit producer", start.Environment["STRATALINT_LEAN_PRODUCER_DLL"]);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "manifest") : "explicit manifest", start.Environment["TRURETURING_REG_MANIFEST"]);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "inventory") : "explicit inventory", start.Environment["TRURETURING_INTERFACE_INVENTORY"]);
                        Assert.Equal(bindings ? Path.Combine(root.FullName, "inventory") : "explicit renderer inventory", start.Environment["SCRIBE_LEAN_INTERFACE_INVENTORY"]);
                    }
                }
            }
            // Returning from this boundary represents a drained and exited child.
            if (position == FailAt) return 37;
            return program == "consumer" ? ConsumerStatus : 0;
        }

        public void Dispose()
        {
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
            root.Delete(recursive: true);
            Error.Dispose();
        }
    }
}
