using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class SearchSectionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepsSuppliedBytesAndAddsTheThreeOriginalSeparators(bool empty)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var selection = Path.Combine(dir.FullName, "search selection.md");
            var exclusions = Path.Combine(dir.FullName, "exclude.md");
            byte[] selected = empty ? [] : [(byte)'a', 0xff, 13, 10, 10];
            byte[] excluded = empty ? [] : [0x00, .. "参数"u8];
            File.WriteAllBytes(selection, selected);
            File.WriteAllBytes(exclusions, excluded);

            string? installed = Environment.GetEnvironmentVariable("SCRIBE_SEARCH_SECTIONS_TEST_COMMAND");
            var command = new ProcessStartInfo(installed ?? "dotnet") { RedirectStandardOutput = true };
            if (installed == null) command.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
            foreach (string arg in new[] { "search-sections", selection, exclusions }) command.ArgumentList.Add(arg);
            using var child = Process.Start(command)!;
            using var bytes = new MemoryStream();
            child.StandardOutput.BaseStream.CopyTo(bytes);
            child.WaitForExit();

            Assert.Equal(0, child.ExitCode);
            Assert.Equal((byte[])[10, .. selected, 10, .. excluded, 10], bytes.ToArray());
        }
        finally { dir.Delete(true); }
    }
}
