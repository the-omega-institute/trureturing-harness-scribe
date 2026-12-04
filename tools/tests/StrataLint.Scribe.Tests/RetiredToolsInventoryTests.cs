using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

public sealed class RetiredToolsInventoryTests
{
    [Theory]
    [InlineData("Meta/tools-release.json")]
    [InlineData("build/tools-releases/archive.tar.gz")]
    public void PlannerAcceptsMissingPathsThroughPlainOrLinkedDirectories(string relativePath)
    {
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(temporary.FullName, relativePath);
            var parent = Path.GetDirectoryName(path)!;
            Assert.True(ToolsRelease.IsPlannerPathAbsent(path));

            Directory.CreateDirectory(parent);
            Assert.True(ToolsRelease.IsPlannerPathAbsent(path));
            Directory.Delete(parent);

            var target = temporary.CreateSubdirectory("target");
            Directory.CreateSymbolicLink(parent, target.FullName);
            Assert.True(ToolsRelease.IsPlannerPathAbsent(path));
            File.WriteAllText(Path.Combine(target.FullName, Path.GetFileName(path)), "present");
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Meta/tools-release.json", "Meta")]
    [InlineData("build/tools-releases/archive.tar.gz", "build")]
    [InlineData("build/tools-releases/archive.tar.gz", "build/tools-releases")]
    public void PlannerRefusesObstructedAncestors(string relativePath, string blockedPath)
    {
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(temporary.FullName, relativePath);
            var obstruction = Path.Combine(temporary.FullName, blockedPath);
            Directory.CreateDirectory(Path.GetDirectoryName(obstruction)!);
            File.WriteAllText(obstruction, "regular file");
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));

            File.Delete(obstruction);
            var target = Path.Combine(temporary.FullName, "target");
            Directory.CreateSymbolicLink(obstruction, target);
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));

            File.WriteAllText(target, "regular file");
            Assert.False(ToolsRelease.IsPlannerPathAbsent(path));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Fact]
    public void InventoryUsesAuthenticatedVirtualPathsAndRechecksAWarmArchive()
    {
        var temporary = Directory.CreateTempSubdirectory();
        try
        {
            var archive = Path.Combine(temporary.FullName, "tools.tar.gz");
            using (var file = File.Create(archive))
            using (var gzip = new GZipStream(file, CompressionMode.Compress))
            using (var tar = new TarWriter(gzip))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "tools"));
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "tools/bin/run")
                {
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserExecute,
                    DataStream = new MemoryStream([2]),
                });
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "tools/LICENSE")
                {
                    DataStream = new MemoryStream([1]),
                });
            }

            var digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
            using var output = new StringWriter();
            RetiredToolsInventory.Write(archive, digest, output);
            Assert.Equal($"{digest}\t2\ntools/LICENSE\ntools/bin/run\n", output.ToString());

            File.WriteAllText(archive, "different bytes");
            var rejected = Assert.Throws<InvalidDataException>(() => RetiredToolsInventory.Write(archive, digest, TextWriter.Null));
            Assert.Contains("tools release digest mismatch", rejected.Message, StringComparison.Ordinal);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }
}
