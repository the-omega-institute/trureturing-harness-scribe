using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal enum FetchProtocol { Members, Entries, Total, Structure }

// Private to a single open ZIP. The reader retains the original strings for diagnostics.
internal sealed class FetchStructure(TextWriter output, Func<string> reply)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static string Hex(string value) => Convert.ToHexString(Utf8.GetBytes(value));
    private static IOException Invalid() => new("Invalid fetch structure response.");

    private string Ask(string frame)
    {
        output.Write(frame + "\n");
        output.Flush();
        return reply();
    }

    private bool Accept(string kind, string fields)
    {
        var result = Ask(kind + "\t" + fields);
        if (result == "ok " + kind) return true;
        if (result == "bad " + kind) return false;
        throw Invalid();
    }

    private static int Index(string slot, int length) =>
        int.TryParse(slot, NumberStyles.None, CultureInfo.InvariantCulture, out var i)
        && i < length && slot == i.ToString(CultureInfo.InvariantCulture) ? i : throw Invalid();

    internal void Archive(IReadOnlyList<ZipArchiveEntry> entries)
    {
        var result = Ask("archive" + string.Concat(entries.Select(e => "\t" + Hex(e.FullName))));
        if (result == "ok archive") return;
        if (result == "missing")
            throw ScribeResourcePack.MissingManifest();
        if (result.Split(' ') is ["path", var slot])
            throw ScribeResourcePack.Repeated(ScribeResourcePackErrorCode.DuplicatePath,
                entries[Index(slot, entries.Count)].FullName);
        throw Invalid();
    }

    internal bool Fields(string[] names, bool root) =>
        Accept(root ? "root" : "fields", string.Join('\t', names.Select(Hex)));

    internal bool Schema(string schema) => Accept("schema", Hex(schema));
    internal bool Version(int version) => Accept("version", version.ToString(CultureInfo.InvariantCulture));
    internal bool Syntax(string digest) => Accept("syntax", Hex(digest));

    internal void Rows(int count, ImmutableArray<ScribeResourcePackEntry> entries)
    {
        output.Write("rows\t" + count.ToString(CultureInfo.InvariantCulture));
        foreach (var entry in entries)
        {
            // Share the engine's grammar, including non-formal planes. Rust decides
            // which parsed coordinates can identify a resource module.
            var parsed = Gid.TryParse(entry.Gid, out _) ? "1" : "0";
            output.Write($"\t{parsed}\t{Hex(entry.Gid)}\t{Hex(entry.Path)}\t{Hex(entry.Sha256)}");
        }
        var result = Ask("");
        if (result == "ok rows") return;
        if (result == "count") throw ScribeResourcePackManifestCodec.CountError();
        if (result.Split(' ') is not [var kind, var slot]) throw Invalid();
        var entryAtFault = entries[Index(slot, entries.Length)];
        throw kind switch
        {
            "gid" => ScribeResourcePack.Repeated(ScribeResourcePackErrorCode.DuplicateGid, entryAtFault.Gid),
            "path" => ScribeResourcePack.Repeated(ScribeResourcePackErrorCode.DuplicatePath, entryAtFault.Path),
            "invalid" => ScribeResourcePackManifestCodec.InvalidManifest(),
            "module" => ScribeResourcePack.NonModule(),
            "row" => ScribeResourcePackManifestCodec.RowError(),
            _ => Invalid(),
        };
    }
}
