using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StrataLint.Scribe.Tests;

public sealed class ResourceManifestTests
{
    [Fact]
    public void FileMapReaderReportsTheResourceHandlerWithoutARepository()
    {
        var workingDirectory = Path.GetPathRoot(AppContext.BaseDirectory)!;
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, ScribeCli.Run(["resources", "--filemap-reader"], workingDirectory, output, error));
        Assert.Equal("StrataLint.Scribe.ScribeResourceCommands" + Environment.NewLine, output.ToString());
        Assert.Empty(error.ToString());

        output.GetStringBuilder().Clear();
        Assert.Equal(2, ScribeCli.Run(["resources", "--filemap-reader", "extra"], workingDirectory, output, error));
        Assert.Empty(output.ToString());
        Assert.Equal(ScribeResourceCommands.Usage + Environment.NewLine, error.ToString());
    }

    [Theory]
    [InlineData("empty", 0, "")]
    [InlineData("missing", 2, "MissingEntry")]
    [InlineData("duplicate", 2, "DuplicatePath")]
    [InlineData("changed", 2, "EntryDigestMismatch")]
    public void VerifyReleaseUsesTheObservedArchive(string scenario, int expectedExit, string reason)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            const string gid = "D5/S0/Test/Fixture";
            var row = new { path = gid + ".scribe.json", gid, sha256 = new string('0', 64) };
            var rows = scenario == "empty" ? Array.Empty<object>() : [row];
            var manifest = new { schema = ScribeResourcePack.SchemaName, version = ScribeResourcePack.SemanticVersion,
                entryCount = rows.Length, entries = rows,
                totalSha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows))) };
            var pack = Path.Combine(dir.FullName, ScribeResourceBundle.ResourceName);
            using (var archive = ZipFile.Open(pack, ZipArchiveMode.Create))
            {
                using (var entry = archive.CreateEntry("manifest.json").Open())
                    entry.Write(JsonSerializer.SerializeToUtf8Bytes(manifest));
                if (scenario is "changed" or "duplicate")
                {
                    var count = scenario == "duplicate" ? 2 : 1;
                    for (var i = 0; i < count; i++)
                        using (var entry = archive.CreateEntry(row.path).Open()) entry.Write("fixture"u8);
                }
            }
            File.WriteAllBytes(Path.Combine(dir.FullName, ScribeResourceBundle.FileName),
                ScribeResourceBundle.Write(File.ReadAllBytes(pack)));
            var error = new StringWriter();
            Assert.Equal(expectedExit, ScribeCli.Run(["resources", "verify-release", "--dir", dir.FullName],
                dir.FullName, TextWriter.Null, error));
            if (expectedExit == 0) Assert.Empty(error.ToString());
            else Assert.Contains(reason, error.ToString(), StringComparison.Ordinal);
        }
        finally { dir.Delete(recursive: true); }
    }
}
