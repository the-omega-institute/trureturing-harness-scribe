using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Dunet;

namespace StrataLint.Engine;

public sealed record RawRepositoryEntry(
    string Path,
    ImmutableArray<byte> Bytes,
    bool ContentWasRead = true);

public sealed class RawRepositorySnapshot
{
    private RawRepositorySnapshot(ImmutableArray<RawRepositoryEntry> entries) => Entries = entries;
    public ImmutableArray<RawRepositoryEntry> Entries { get; }

    public static RawRepositorySnapshot Create(IEnumerable<RawRepositoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new RawRepositorySnapshot(entries.ToImmutableArray());
    }
}

public sealed class RepositoryFile
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly Lazy<string> text;

    internal RepositoryFile(
        RepoPath path,
        ImmutableArray<byte> rawBytes,
        bool contentWasRead = true)
    {
        Path = path;
        RawBytes = rawBytes;
        ContentWasRead = contentWasRead;
        text = new(() => StrictUtf8.GetString(RawBytes.AsSpan()));
    }

    public RepoPath Path { get; }

    public ImmutableArray<byte> RawBytes { get; }

    internal bool ContentWasRead { get; }

    public string Text => text.Value;
}

public sealed class RepositorySnapshot
{
    private RepositorySnapshot(ImmutableDictionary<RepoPath, RepositoryFile> files) => Files = files;

    public ImmutableDictionary<RepoPath, RepositoryFile> Files { get; }

    internal static RepositorySnapshot Create(ImmutableDictionary<RepoPath, RepositoryFile> files) => new(files);

    public bool TryGetFile(string path, [NotNullWhen(true)] out RepositoryFile? file)
    {
        if (RepoPath.TryCreate(path, out var repoPath) && Files.TryGetValue(repoPath, out file))
        {
            return true;
        }

        file = null;
        return false;
    }
}

[Union(EnableImplicitConversions = false)]
public partial record SnapshotDecodeOutcome
{
    public partial record Decoded(RepositorySnapshot Snapshot);

    public partial record InfrastructureFailure(string Message);
}

public static class SnapshotDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static SnapshotDecodeOutcome Decode(RawRepositorySnapshot raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        try
        {
            var builder = ImmutableDictionary.CreateBuilder<RepoPath, RepositoryFile>();
            var folded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in raw.Entries)
            {
                if (!RepoPath.TryCreate(entry.Path, out var path))
                {
                    throw new FormatException($"Repository path is invalid: {entry.Path}.");
                }

                if (!folded.Add(path.Value) || builder.ContainsKey(path))
                {
                    throw new FormatException($"Repository path is duplicated or case-colliding: {path.Value}.");
                }

                try
                {
                    _ = StrictUtf8.GetCharCount(entry.Bytes.AsSpan());
                }
                catch (DecoderFallbackException exception)
                {
                    throw new FormatException(
                        $"Repository file must be strict UTF-8: {path.Value}.",
                        exception);
                }
                builder.Add(path, new RepositoryFile(
                    path,
                    entry.Bytes,
                    entry.ContentWasRead));
            }

            return new SnapshotDecodeOutcome.Decoded(RepositorySnapshot.Create(builder.ToImmutable()));
        }
        catch (FormatException exception)
        {
            return new SnapshotDecodeOutcome.InfrastructureFailure(exception.Message);
        }
    }
}
