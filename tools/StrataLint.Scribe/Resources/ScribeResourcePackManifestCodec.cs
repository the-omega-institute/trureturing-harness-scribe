using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StrataLint.Scribe;

internal static class ScribeResourcePackManifestCodec
{
    internal static byte[] Encode(ScribeResourcePackManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(
        new JsonObject
        {
            ["schema"] = manifest.Schema,
            ["version"] = manifest.Version,
            ["entryCount"] = manifest.EntryCount,
            ["entries"] = EntriesNode(manifest.Entries),
            ["totalSha256"] = manifest.TotalSha256,
        });

    /// <summary>The identity preimage is compact UTF-8 JSON of the path-sorted entry array.</summary>
    internal static byte[] EncodeEntries(ImmutableArray<ScribeResourcePackEntry> entries) =>
        JsonSerializer.SerializeToUtf8Bytes(EntriesNode(entries));

    private static JsonArray EntriesNode(ImmutableArray<ScribeResourcePackEntry> entries) => new(
        entries.Select(entry => (JsonNode)new JsonObject
        {
            ["path"] = entry.Path,
            ["gid"] = entry.Gid,
            ["sha256"] = entry.Sha256,
        }).ToArray());

    internal static ScribeResourcePackManifest Decode(byte[] bytes, Func<string, string, bool>? checkTotal = null,
        FetchStructure? structure = null)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            RequireFields(root, structure, true, "schema", "version", "entryCount", "entries", "totalSha256");
            var schema = String(root, "schema");
            if (!(structure?.Schema(schema) ?? schema == ScribeResourcePack.SchemaName))
                throw Error(ScribeResourcePackErrorCode.SchemaMismatch, "Unsupported resource pack schema.");
            var version = root.GetProperty("version").GetInt32();
            if (!(structure?.Version(version) ?? version == ScribeResourcePack.SemanticVersion))
                throw Error(ScribeResourcePackErrorCode.VersionMismatch, "Unsupported resource pack semantic version.");
            var entries = root.GetProperty("entries").EnumerateArray().Select(item =>
            {
                RequireFields(item, structure, false, "path", "gid", "sha256");
                return new ScribeResourcePackEntry(String(item, "path"), String(item, "gid"), String(item, "sha256"));
            }).ToImmutableArray();
            var count = root.GetProperty("entryCount").GetInt32();
            if (structure is null) RequireEntries(count, entries);
            else structure.Rows(count, entries);
            var total = String(root, "totalSha256");
            checkTotal ??= StringComparer.Ordinal.Equals;
            if (!(structure?.Syntax(total) ?? IsDigest(total))
                || !checkTotal(total, ScribeResourcePack.Digest(EncodeEntries(entries))))
                throw Error(ScribeResourcePackErrorCode.TotalDigestMismatch, "Ordered entry list digest differs.");
            return new ScribeResourcePackManifest(schema, version, count, entries, total);
        }
        catch (ScribeResourcePackException) { throw; }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw InvalidManifest(exception);
        }
    }

    internal static ScribeResourcePackException InvalidManifest(Exception? cause = null) =>
        new(ScribeResourcePackErrorCode.InvalidManifest, "The manifest is not a valid resource pack manifest.", cause);

    private static void RequireEntries(int count, ImmutableArray<ScribeResourcePackEntry> entries)
    {
        if (count != entries.Length)
            throw CountError();
        ScribeResourcePack.RequireUnique(entries.Select(item => item.Gid), ScribeResourcePackErrorCode.DuplicateGid);
        ScribeResourcePack.RequireUnique(entries.Select(item => item.Path), ScribeResourcePackErrorCode.DuplicatePath);
        string? previous = null;
        foreach (var entry in entries)
        {
            if (entry.Path != ScribeResourcePack.ResourcePath(entry.Gid)
                || previous is not null && StringComparer.Ordinal.Compare(previous, entry.Path) >= 0
                || !IsDigest(entry.Sha256))
                throw RowError();
            previous = entry.Path;
        }
    }

    internal static ScribeResourcePackException CountError() =>
        Error(ScribeResourcePackErrorCode.InvalidManifest, "Entry count does not match the entry list.");

    internal static ScribeResourcePackException RowError() =>
        Error(ScribeResourcePackErrorCode.InvalidManifest, "Entries require canonical paths, ascending path order and lowercase SHA-256 digests.");

    private static void RequireFields(JsonElement value, FetchStructure? structure, bool root, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw Error(ScribeResourcePackErrorCode.InvalidManifest, "Manifest objects must be JSON objects.");
        var names = value.EnumerateObject().Select(item => item.Name).ToArray();
        if (structure is not null ? !structure.Fields(names, root) :
            names.Length != fields.Length
            || names.Distinct(StringComparer.Ordinal).Count() != names.Length
            || fields.Except(names, StringComparer.Ordinal).Any())
            throw Error(ScribeResourcePackErrorCode.InvalidManifest, "Manifest fields must match the schema exactly.");
    }

    private static string String(JsonElement value, string name) => value.GetProperty(name).GetString()
        ?? throw Error(ScribeResourcePackErrorCode.InvalidManifest, $"Manifest field {name} cannot be null.");

    private static bool IsDigest(string value) => value.Length == 64
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static ScribeResourcePackException Error(ScribeResourcePackErrorCode reason, string message) => new(reason, message);
}
