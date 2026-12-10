using System.Diagnostics;
using System.Text;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class SeatRecoveryBriefTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsFlightAttemptAndWorktreeVerbatimAndAppendsTheOriginalBytes(bool empty)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(temp.FullName, "previous brief.md");
            byte[] original = empty ? [] : [0xff, 0x00, 13, 10, (byte)'x'];
            File.WriteAllBytes(source, original);
            string? installed = Environment.GetEnvironmentVariable("SCRIBE_SEAT_RECOVERY_TEST_COMMAND");
            var command = new ProcessStartInfo(installed ?? "dotnet") { RedirectStandardOutput = true };
            if (installed is null) command.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
            foreach (string value in new[] { "seat-recovery-brief", source, "2026-09-06T12:13:14Z", "02", "0123456789abcdef01234567", "/work/有 空格" })
                command.ArgumentList.Add(value);
            using var child = Process.Start(command)!;
            using var bytes = new MemoryStream();
            child.StandardOutput.BaseStream.CopyTo(bytes);
            child.WaitForExit();
            Assert.Equal(0, child.ExitCode);
            byte[] document = bytes.ToArray();
            string heading = Encoding.UTF8.GetString(document, 0, document.Length - original.Length);
            Assert.StartsWith("> RESUME NOTE (orchestrator, 2026-09-06T12:13:14Z) — this is ATTEMPT 02 of flight `0123456789abcdef01234567`.", heading);
            Assert.Contains("The worktree `/work/有 空格`", heading);
            Assert.EndsWith("Everything below is the original brief.\n\n", heading);
            Assert.Equal(original, document[(document.Length - original.Length)..]);
        }
        finally { temp.Delete(true); }
    }
}
