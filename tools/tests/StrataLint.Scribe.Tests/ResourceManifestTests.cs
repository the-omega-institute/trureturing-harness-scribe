using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StrataLint.Scribe.Tests;

public sealed class ResourceManifestTests
{
    [Theory]
    [InlineData(1, 2, "InvalidManifest: Entry count does not match the entry list.")]
    [InlineData(0, 1, "TotalDigestMismatch: Ordered entry list digest differs.")]
    public void InvalidManifestFieldsFailBeforeTheTotalExchange(int count, int status, string message)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "malformed.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using var entry = zip.CreateEntry("manifest.json").Open();
                JsonSerializer.Serialize(entry, new { schema = ScribeResourcePack.SchemaName,
                    version = ScribeResourcePack.SemanticVersion, entryCount = count,
                    entries = Array.Empty<object>(), totalSha256 = "bad\trequired\npresent\n" });
            }
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(status, ScribeCli.Run(["resources", "--fetch-reader", "--pack", path,
                "--entry-digests", "--manifest-total"], dir.FullName, output, error, new StringReader("")));
            Assert.Empty(output.ToString());
            Assert.Equal(message + Environment.NewLine, error.ToString());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("ok total\nok\n", 0, "")]
    [InlineData("mismatch total\n", 1, "TotalDigestMismatch: Ordered entry list digest differs.")]
    [InlineData("", 2, "Invalid fetch total response.")]
    [InlineData("ok total", 2, "Invalid fetch total response.")]
    [InlineData("ok\n", 2, "Invalid fetch total response.")]
    [InlineData("ok total\nok total\n", 2, "Invalid fetch membership response.")]
    public void FetchWaitsForTheOrderedTotalBeforeMembership(string reply, int status, string message)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "empty.zip");
            var total = ScribeResourcePack.Write(path, []).TotalSha256;
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(status, ScribeCli.Run(["resources", "--fetch-reader", "--pack", path,
                "--entry-digests", "--manifest-total"], dir.FullName, output, error, new StringReader(reply)));
            var frames = $"total\t{total}\t{total}\n";
            if (reply.StartsWith("ok total\n", StringComparison.Ordinal)) frames += "required\npresent\n";
            if (status == 0) frames += $"payloads\t0\t{total}\n";
            Assert.Equal(frames, output.ToString());
            Assert.Equal(status == 0 ? "" : message + Environment.NewLine, error.ToString());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void FetchSendsTheCanonicalHashAndStandaloneVerifyStillRejectsTheWrongTotal()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "missing.zip");
            const string gid = "D5/S0/Test/A";
            const string name = gid + ".scribe.json";
            var sha256 = new string('a', 64);
            var declared = new string('0', 64);
            var canonical = JsonSerializer.SerializeToUtf8Bytes(new[] { new { path = name, gid, sha256 } });
            var observed = Convert.ToHexStringLower(SHA256.HashData(canonical));
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using var entry = zip.CreateEntry("manifest.json").Open();
                JsonSerializer.Serialize(entry, new { schema = ScribeResourcePack.SchemaName,
                    version = ScribeResourcePack.SemanticVersion, entryCount = 1,
                    entries = new[] { new { sha256, gid, path = name } }, totalSha256 = declared });
            }
            var output = new StringWriter();
            var error = new StringWriter();
            // A mocked acceptance of a wrong total must reach the next decision.
            Assert.Equal(2, ScribeCli.Run(["resources", "--fetch-reader", "--pack", path,
                "--entry-digests", "--manifest-total"], dir.FullName, output, error,
                new StringReader("ok total\nmissing 0\n")));
            Assert.Equal($"total\t{declared}\t{observed}\nrequired\t{Convert.ToHexString(Encoding.UTF8.GetBytes(name))}\npresent\n",
                output.ToString());
            Assert.Equal($"MissingEntry: Missing resource: {name}.{Environment.NewLine}", error.ToString());
            output.GetStringBuilder().Clear();
            error.GetStringBuilder().Clear();
            Assert.Equal(1, ScribeCli.Run(["resources", "verify", "--pack", path], dir.FullName, output, error));
            Assert.Empty(output.ToString());
            Assert.Equal("TotalDigestMismatch: Ordered entry list digest differs." + Environment.NewLine, error.ToString());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("ok\nmismatch 0\n", 1, "EntryDigestMismatch: Resource digest differs: D5/S0/Test/A.scribe.json.")]
    [InlineData("ok\n", 2, "Invalid fetch digest response.")]
    [InlineData("ok\nok 1\n", 2, "Invalid fetch digest response.")]
    [InlineData("ok\nok 0", 2, "Invalid fetch digest response.")]
    [InlineData("ok\nok 0\nok 0\n", 2, "Invalid fetch digest response.")]
    [InlineData("ok\nok 0\nmismatch 1\n", 1, "EntryDigestMismatch: Resource digest differs: D5/S0/Test/B.scribe.json.", true)]
    public void FetchDigestReplyIsRequiredForTheCurrentEntry(string reply, int status, string message,
        bool twoEntries = false)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var bytes = "fixture"u8.ToArray();
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            // With two entries the mocked parent accepts the first wrong digest
            // and rejects the second. The reader must use the parent's decision.
            var declared = twoEntries ? new string('0', 64) : digest;
            var rows = new[] { "D5/S0/Test/A", "D5/S0/Test/B" }.Take(twoEntries ? 2 : 1)
                .Select(gid => new { path = gid + ".scribe.json", gid, sha256 = declared }).ToArray();
            var manifest = new { schema = ScribeResourcePack.SchemaName, version = ScribeResourcePack.SemanticVersion,
                entryCount = rows.Length, entries = rows,
                totalSha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows))) };
            var path = Path.Combine(dir.FullName, "fixture.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var row in rows.Reverse())
                {
                    using var entry = zip.CreateEntry(row.path).Open();
                    entry.Write(bytes);
                }
                using var metadata = zip.CreateEntry("manifest.json").Open();
                metadata.Write(JsonSerializer.SerializeToUtf8Bytes(manifest));
            }
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(status, ScribeCli.Run(["resources", "--fetch-reader", "--pack", path, "--entry-digests"],
                dir.FullName, output, error, new StringReader(reply)));
            Assert.EndsWith(string.Concat(rows.Select((_, index) => $"digest\t{index}\t{declared}\t{digest}\n")),
                output.ToString());
            Assert.Equal(message + Environment.NewLine, error.ToString());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void FetchReaderReportsOnlyPayloadFactsAndStandaloneVerifyKeepsItsSummary()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "empty.zip");
            var manifest = ScribeResourcePack.Write(path, []);
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(0, ScribeCli.Run(["resources", "--fetch-reader", "--pack", path], dir.FullName,
                output, error, new StringReader("ok\n")));
            Assert.Equal($"required\npresent\npayloads\t0\t{manifest.TotalSha256}\n", output.ToString());
            output.GetStringBuilder().Clear();
            Assert.Equal(0, ScribeCli.Run(["resources", "verify", "--pack", path], dir.FullName, output, error));
            Assert.Equal($"resources verify: entries=0 totalSha256={manifest.TotalSha256}{Environment.NewLine}",
                output.ToString());
            Assert.Empty(error.ToString());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("missing 0\n", "MissingEntry: Missing resource: D5/S0/Test/A.scribe.json.")]
    [InlineData("extra 0\n", "UnexpectedEntry: Unexpected resource: z\t中.")]
    [InlineData("", "Invalid fetch membership response.")]
    [InlineData("extra 2\n", "Invalid fetch membership response.")]
    [InlineData("ok", "Invalid fetch membership response.")]
    public void FetchReaderExchangesOrderedPathsBeforePayloads(string reply, string message)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            const string gid = "D5/S0/Test/A";
            var rows = new[] { new { path = gid + ".scribe.json", gid, sha256 = new string('0', 64) } };
            var manifest = new { schema = ScribeResourcePack.SchemaName, version = ScribeResourcePack.SemanticVersion,
                entryCount = rows.Length, entries = rows,
                totalSha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows))) };
            var path = Path.Combine(dir.FullName, "fixture.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntry("z\t中");
                zip.CreateEntry("a\n");
                using var entry = zip.CreateEntry("manifest.json").Open();
                entry.Write(JsonSerializer.SerializeToUtf8Bytes(manifest));
            }
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(2, ScribeCli.Run(["resources", "--fetch-reader", "--pack", path], dir.FullName,
                output, error, new StringReader(reply)));
            Assert.Equal("required\t44352F53302F546573742F412E7363726962652E6A736F6E\npresent\t7A09E4B8AD\t610A\n",
                output.ToString());
            Assert.Equal(message + Environment.NewLine, error.ToString());
        }
        finally { dir.Delete(recursive: true); }
    }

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
