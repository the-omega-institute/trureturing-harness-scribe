using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class SeatDispatchBriefTests
{
    private const string Flight = "0123456789abcdef01234567";

    [Theory]
    [InlineData("C", false)]
    [InlineData("C", true)]
    [InlineData("en_US.UTF-8", false)]
    [InlineData("en_US.UTF-8", true)]
    public void ReproducesTheHostSubstitutionForTheSuppliedSafetyFile(string locale, bool malformed)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var brief = Path.Combine(temp.FullName, "review draft");
            var safety = Path.Combine(temp.FullName, "scratch safety");
            byte[] body = [0xff, .. "__FLIGHT__\r\n"u8];
            byte[] block = [.. "政策 __FLIGHT____FLIGHT__\r\n"u8, .. (malformed ? new byte[] { 0xff } : []), .. "last __FLIGHT__"u8];
            File.WriteAllBytes(brief, body);
            File.WriteAllBytes(safety, block);
            var original = new ProcessStartInfo("sed");
            original.ArgumentList.Add($"s/__FLIGHT__/{Flight}/g");
            original.ArgumentList.Add(safety);

            string? installed = Environment.GetEnvironmentVariable("SCRIBE_SEAT_BRIEF_TEST_COMMAND");
            var selected = new ProcessStartInfo(installed ?? "dotnet");
            if (installed == null) selected.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
            foreach (string arg in new[] { "seat-dispatch-brief", brief, safety, Flight })
                selected.ArgumentList.Add(arg);

            var old = Capture(original, locale);
            var current = Capture(selected, locale);
            Assert.Equal(old.Code == 0 ? 0 : 16, current.Code);
            Assert.Equal((byte[])[.. body, 10, .. old.Bytes], current.Bytes);
            Assert.Equal(old.Error, current.Error);
        }
        finally { temp.Delete(true); }
    }

    private static (int Code, byte[] Bytes, string Error) Capture(ProcessStartInfo start, string locale)
    {
        start.Environment["LC_ALL"] = locale;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using var child = Process.Start(start)!;
        using var output = new MemoryStream();
        child.StandardOutput.BaseStream.CopyTo(output);
        string error = child.StandardError.ReadToEnd();
        child.WaitForExit();
        return (child.ExitCode, output.ToArray(), error);
    }
}
