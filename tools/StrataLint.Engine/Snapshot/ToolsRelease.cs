using StrataLint.Runtime;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace StrataLint.Engine;

// Repository revisions own the release pin. Historical sources always come from the
// archive authenticated by that revision; the working directory may hold another release.
internal sealed class ToolsRelease
{
    internal const string PinPath = "Meta/tools-release.json";
    internal sealed record Member(string Mode, ImmutableArray<byte> Bytes, byte[] Hash);
    internal IReadOnlyDictionary<string, Member> Files { get; }
    private ToolsRelease(Dictionary<string, Member> files) => Files = files;

    // One invocation may compare a base and a candidate repeatedly. Keep only the
    // most recent pair, addressed by the SHA-256 of their complete compressed bytes.
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, ToolsRelease> Cache = new(StringComparer.Ordinal);

    internal static ToolsRelease? Current(string root)
    {
        var path = Path.Combine(root, PinPath);
        return File.Exists(path) ? Read(root, File.ReadAllBytes(path)) : null;
    }

    // Pin reads also serve ordinary snapshots. Resolve the bundled helper
    // beside the caller without a dependency on the Scribe assembly.
    private static (int ExitCode, byte[] Output, byte[] Error) RunPinReader(
        IReadOnlyList<string> arguments, ReadOnlyMemory<byte> input)
    {
        var platform = (OperatingSystem.IsLinux(), OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
        {
            (true, _, Architecture.X64) => "linux-x86_64",
            (true, _, Architecture.Arm64) => "linux-aarch64",
            (_, true, Architecture.Arm64) => "macos-aarch64",
            _ => null,
        };
        var executable = Path.Combine(AppContext.BaseDirectory, "tools-release-members-" + platform);
        if (platform is null || !File.Exists(executable))
            throw new InvalidDataException($"tools release reader unavailable for {PinPath}");
        try
        {
            var result = BoundedProcessRunner.Run(executable, arguments, AppContext.BaseDirectory,
                TimeSpan.FromSeconds(15), 4096, input);
            return (result.ExitCode, result.StandardOutput, result.StandardError);
        }
        catch (Exception error) when (error is Win32Exception or TimeoutException)
        {
            throw new InvalidDataException($"tools release reader failed for {PinPath}: {error.Message}", error);
        }
    }

    internal static string ReadDigest(ReadOnlyMemory<byte> pin,
        Func<IReadOnlyList<string>, ReadOnlyMemory<byte>, (int ExitCode, byte[] Output, byte[] Error)>? run = null)
    {
        run ??= RunPinReader;
        var result = run(["pin", pin.Length.ToString(CultureInfo.InvariantCulture)], pin);
        if (result is { ExitCode: 1, Output.Length: 0, Error.Length: 0 })
            throw new InvalidDataException($"invalid SHA-256 in {PinPath}");
        if (result is not { ExitCode: 0, Output.Length: 32, Error.Length: 0 })
            throw new InvalidDataException($"tools release reader failed for {PinPath}");
        return Convert.ToHexStringLower(result.Output);
    }

    private static bool IsDigest(string? digest) =>
        digest is { Length: 64 } && digest.All(char.IsAsciiHexDigitLower);

    private static string ArchivePath(string root, string digest) =>
        Path.Combine(root, "build", "tools-releases", digest + ".tar.gz");

    internal static ToolsRelease ReadArchive(string path, string digest, bool verifyCachedArchive)
    {
        if (!IsDigest(digest)) throw new InvalidDataException("invalid tools archive SHA-256");
        lock (CacheLock)
        {
            Cache.TryGetValue(digest, out var cached);
            if (cached is not null && !verifyCachedArchive) return cached;
            using var archive = File.OpenRead(path);
            if (Convert.ToHexStringLower(SHA256.HashData(archive)) != digest)
                throw new InvalidDataException($"tools release digest mismatch: {path}");
            if (cached is not null) return cached;
            archive.Position = 0;
            using var gzip = new GZipStream(archive, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            var files = new Dictionary<string, Member>(StringComparer.Ordinal);
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.EntryType == TarEntryType.Directory) continue;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    || !entry.Name.StartsWith("tools/", StringComparison.Ordinal)
                    || !RepoPath.TryCreate(entry.Name, out _))
                    throw new InvalidDataException($"invalid tools release member: {entry.Name}");
                var bytes = new byte[checked((int)entry.Length)];
                entry.DataStream?.ReadExactly(bytes);
                var mode = (entry.Mode & UnixFileMode.UserExecute) != 0 ? "100755" : "100644";
                files.Add(entry.Name, new(mode, ImmutableCollectionsMarshal.AsImmutableArray(bytes), SHA256.HashData(bytes)));
            }
            if (files.Count == 0) throw new InvalidDataException("empty tools release");
            if (Cache.Count >= 2) Cache.Remove(Cache.Keys.First());
            return Cache[digest] = new ToolsRelease(files);
        }
    }

    private static ToolsRelease Read(string root, ReadOnlyMemory<byte> pin, bool verifyCachedArchive = false)
    {
        var digest = ReadDigest(pin);
        return ReadArchive(ArchivePath(root, digest), digest, verifyCachedArchive);
    }

    internal static IEnumerable<(string Path, RawChangeKind Kind)> Changes(string root, string revision)
    {
        RequireFullRevision(revision);
        var previous = GitRepositorySnapshotReader.ReadRevision(root, revision, ["tools"], includeInventory: true);
        var current = GitRepositorySnapshotReader.ReadCurrent(root, pathspecs: ["tools"]);
        return Changes(previous, current);
    }

    internal static IEnumerable<(string Path, RawChangeKind Kind)> PlannerChanges(string root, string revision,
        Func<string, bool, ImmutableArray<string>?> removedMembers, Action<string>? observeBase = null)
    {
        RequireFullRevision(revision);
        var previous = GitRepositorySnapshotReader.ReadRevision(root, revision, ["tools"],
            includeInventory: true, expandToolsRelease: false);
        if (previous.Entries.FirstOrDefault(entry => entry.Path == PinPath) is { } pin)
        {
            RequireNoTrackedTools(previous);
            var digest = ReadDigest(pin.Bytes.AsMemory());
            observeBase?.Invoke(digest);
            var archive = ArchivePath(root, digest);
            if (IsPlannerPathAbsent(Path.Combine(root, PinPath)) && IsPlannerPathAbsent(archive))
            {
                var names = GitRepositorySnapshotReader.ReadCurrent(root, readContents: static _ => false,
                    pathspecs: ["tools"]);
                if (removedMembers(digest, names.Entries.Any(entry => IsTool(entry.Path))) is { } removed
                    && IsPlannerPathAbsent(archive))
                    return removed.Select(path => (path, RawChangeKind.Deleted));
            }
            var release = ReadArchive(archive, digest, verifyCachedArchive: true);
            previous = release.Expand(previous, IsTool, static _ => true, null);
        }
        return Changes(previous, GitRepositorySnapshotReader.ReadCurrent(root, pathspecs: ["tools"]));
    }

    internal static bool IsPlannerPathAbsent(string path)
    {
        // The leaf probe can report a missing path when an ancestor blocks traversal.
        // Walk back to the first existing entry and let the comparator handle obstructions.
        try
        {
            for (string? probe = path; probe is not null; probe = Path.GetDirectoryName(probe))
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(probe); }
                catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
                {
                    continue;
                }

                if (probe == path || (attributes & FileAttributes.Directory) == 0)
                    return false;
                return (attributes & FileAttributes.ReparsePoint) == 0
                    || Directory.ResolveLinkTarget(probe, returnFinalTarget: true) is { Exists: true };
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return false;
    }

    private static void RequireFullRevision(string revision)
    {
        if (revision.Length != 40 || !revision.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("a tools release change requires the full base commit SHA");
    }

    internal static bool IsTool(string path) => path.StartsWith("tools/", StringComparison.Ordinal);

    private static void RequireNoTrackedTools(RawRepositorySnapshot snapshot)
    {
        if (snapshot.Entries.Any(entry => IsTool(entry.Path)))
            throw new InvalidDataException("revision contains both tracked tools and a tools release pin");
    }

    internal static IEnumerable<(string Path, RawChangeKind Kind)> Changes(
        RawRepositorySnapshot previous, RawRepositorySnapshot current)
    {
        var oldFiles = previous.Entries.Where(entry => IsTool(entry.Path))
            .ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var newFiles = current.Entries.Where(entry => IsTool(entry.Path))
            .ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var oldModes = previous.PathInventory.ToDictionary(entry => entry.Path, entry => entry.EffectiveMode, StringComparer.Ordinal);
        var newModes = current.PathInventory.ToDictionary(entry => entry.Path, entry => entry.EffectiveMode, StringComparer.Ordinal);
        foreach (var path in oldFiles.Keys.Union(newFiles.Keys, StringComparer.Ordinal))
        {
            if (!oldFiles.TryGetValue(path, out var oldFile))
                yield return (path, RawChangeKind.Added);
            else if (!newFiles.TryGetValue(path, out var newFile))
                yield return (path, RawChangeKind.Deleted);
            else if (oldModes[path] != newModes[path] || !oldFile.Bytes.AsSpan().SequenceEqual(newFile.Bytes.AsSpan()))
                yield return (path, RawChangeKind.Modified);
        }
    }

    internal static RawRepositorySnapshot AtRevision(string root, RawRepositorySnapshot snapshot,
        Func<string, bool> select, Func<string, bool> readContents,
        Action<string, ReadOnlyMemory<byte>>? observeContentDigest = null, bool verifyCachedArchive = false)
    {
        var pin = snapshot.Entries.FirstOrDefault(entry => entry.Path == PinPath);
        if (pin is null) return snapshot;
        RequireNoTrackedTools(snapshot);
        return Read(root, pin.Bytes.AsMemory(), verifyCachedArchive).Expand(snapshot, select, readContents, observeContentDigest);
    }

    private RawRepositorySnapshot Expand(RawRepositorySnapshot snapshot, Func<string, bool> select,
        Func<string, bool> readContents, Action<string, ReadOnlyMemory<byte>>? observeContentDigest)
    {
        var entries = snapshot.Entries.Where(entry => entry.Path != PinPath || select(entry.Path))
            .Select(entry => entry.Path == PinPath && !readContents(PinPath)
                ? entry with { Bytes = [], ContentWasRead = false } : entry).ToList();
        var inventory = snapshot.PathInventory.IsDefault ? null : snapshot.PathInventory
            .Where(entry => entry.Path != PinPath || select(entry.Path)).ToList();
        foreach (var (path, file) in Files.Where(pair => select(pair.Key)))
        {
            var read = readContents(path);
            entries.Add(new(path, read ? file.Bytes : [], ContentWasRead: read));
            inventory?.Add(new(path, null, "regular", file.Mode, null));
            observeContentDigest?.Invoke(path, file.Hash);
        }
        return RawRepositorySnapshot.Create(entries.OrderBy(entry => entry.Path, StringComparer.Ordinal),
            inventory is null ? default : [.. inventory.OrderBy(entry => entry.Path, StringComparer.Ordinal)]);
    }
}
