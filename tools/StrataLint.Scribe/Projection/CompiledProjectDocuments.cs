using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class CompiledProjectDocuments
{
    internal static IEnumerable<string> Read(MetadataReader metadata, string root, string project, string expected,
        string manifest, string owner)
    {
        var sha256 = new Guid("8829d00f-11b8-4213-878b-770e8597ac16");
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var handle in metadata.Documents)
        {
            var document = metadata.GetDocument(handle);
            var name = metadata.GetString(document.Name).Replace('\\', '/');
            if (!name.StartsWith(root + project, StringComparison.Ordinal) || !name.EndsWith(".cs", StringComparison.Ordinal))
                continue;
            var path = name[root.Length..];
            if (path.Split('/').Any(part => part is "obj" or "bin")) continue;
            if (!RepoPath.TryCreate(path, out _) || metadata.GetGuid(document.HashAlgorithm) != sha256)
                throw new InvalidDataException($"{manifest}: invalid compiled {owner} source: {path}");
            var hash = metadata.GetBlobBytes(document.Hash);
            if (hash.Length != SHA256.HashSizeInBytes || !entries.TryAdd(path, Convert.ToHexStringLower(hash)))
                throw new InvalidDataException($"{manifest}: invalid or duplicate compiled {owner} source: {path}");
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, hash) in entries)
            digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + hash + "\n"));
        if (entries.Count == 0 || Convert.ToHexStringLower(digest.GetHashAndReset()) != expected)
            throw new InvalidDataException($"{manifest}: compiled {owner} project source checksum does not match");
        return entries.Keys;
    }
}
