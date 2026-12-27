using StrataLint.Runtime;
using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace StrataLint.Engine;

internal static class GitRepositorySnapshotReader
{
    private const int MaximumGitOutputBytes = 64 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // readContents only projects regular bodies, never entries or link bytes.
    // FILEMAP policy bytes are retained for the same structural validation and
    // effective inventory as the full reader. pathspecs bound enumeration itself:
    // a scoped reader probes only paths inside them plus the referents of links it
    // retains, so its cost follows its inputs rather than the repository size, and
    // each retained link is validated as the full reader validates it. Include the
    // policy documents in the scope when links inside it must be validated.
    internal static RawRepositorySnapshot ReadCurrent(string repositoryRoot,
        Func<string, bool>? readContents = null, IReadOnlyList<string>? pathspecs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        var root = Path.GetFullPath(repositoryRoot);
        var read = Collect(root, readContents, pathspecs);
        if (pathspecs is not null)
        {
            // A referent that is not itself an enumerated path may lie wholly or partly
            // outside the scope. Chains and links inside target directories are rejected,
            // so one widening reaches every path the full reader checks for these links.
            var discovered = read.Paths.ToHashSet(StringComparer.Ordinal);
            var missing = read.Entries.Where(entry => read.Links.Contains(entry.Path))
                .Select(static entry => FileMapSymlinkPolicy.Referent(entry.Path, entry.Bytes.AsSpan()))
                .OfType<string>()
                .Where(referent => !discovered.Contains(referent))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (missing.Length > 0)
                read = Collect(root, readContents,
                    [.. pathspecs, .. missing.Select(static referent => ":(literal)" + referent)]);
        }

        FileMapSymlinkPolicy.ValidateSnapshot(read.Entries, read.Links, read.Paths, path =>
        {
            FileMapSymlinkPolicy.RequirePlainAncestors(root, path, read.InspectedDirectories);
            var info = new FileInfo(Path.Combine(root, path));
            return info.Exists || Directory.Exists(info.FullName) || info.LinkTarget is not null;
        });
        return RawRepositorySnapshot.Create(read.Entries);
    }

    private static (ImmutableArray<RawRepositoryEntry>.Builder Entries,
        HashSet<string> Links, string[] Paths,
        HashSet<string> InspectedDirectories) Collect(string root,
        Func<string, bool>? readContents, IReadOnlyList<string>? pathspecs)
    {
        var scopes = EnumerationScopes(pathspecs).ToArray();
        var tracked = GitIndexRepositoryFiles.Read(root, scopes[0]);
        if (scopes.Length > 1)
        {
            for (var index = 1; index < scopes.Length; index++)
            {
                var scope = scopes[index];
                foreach (var (path, entry) in GitIndexRepositoryFiles.Read(root, scope))
                {
                    if (tracked.TryGetValue(path, out var previous) && previous.Mode != entry.Mode)
                        throw new InvalidOperationException($"git index mode changed during enumeration: {path}");
                    tracked[path] = entry;
                }
            }
        }
        var untracked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in UntrackedEnumerationScopes(root, pathspecs))
            untracked.UnionWith(ParseNulStrings(Git(root,
                ["ls-files", "--others", "--exclude-standard", "-z", .. scope])));
        var paths = tracked.Keys
            .Concat(untracked)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var entries = ImmutableArray.CreateBuilder<RawRepositoryEntry>();
        var links = new HashSet<string>(StringComparer.Ordinal);
        var inspectedDirectories = new HashSet<string>(StringComparer.Ordinal);
        for (var offset = 0; offset < paths.Length; offset += ProbeWindowPaths)
        {
            var probes = new PathProbe[Math.Min(ProbeWindowPaths, paths.Length - offset)];
            // Path validation and ancestor inspection keep path order; each failure is
            // raised when its own path is reached, exactly as a sequential read would.
            for (var index = 0; index < probes.Length; index++)
            {
                var path = paths[offset + index];
                var probe = probes[index] = new PathProbe(path, Path.Combine(root, path));
                try
                {
                    if (!RepoPath.TryCreate(path, out _))
                    {
                        throw new InvalidOperationException($"git emitted an invalid repository path: {path}");
                    }

                    if (tracked.TryGetValue(path, out var indexed) && !IsSupportedMode(indexed.Mode))
                    {
                        throw new InvalidOperationException(
                            $"non-regular repository entry {path} has git mode {indexed.Mode}");
                    }

                    FileMapSymlinkPolicy.RequirePlainAncestors(root, path, inspectedDirectories);
                    probe.WantsContents = readContents is null || readContents(path) || FileMapDocuments.IsPolicyPath(path);
                }
                catch (Exception exception)
                {
                    probe.Failure = ExceptionDispatchInfo.Capture(exception);
                }
            }

            // Independent lstat and body reads run concurrently; results stay indexed.
            if (probes.Length >= ParallelProbeThreshold)
                Parallel.ForEach(probes, static probe => probe.Load());
            else
                foreach (var probe in probes) probe.Load();

            foreach (var probe in probes)
            {
                probe.Failure?.Throw();
                var path = probe.Path;
                if (probe.LinkTarget is { } target)
                {
                    var linkBytes = ReadLinkBytes(root, probe.FullPath, target);
                    links.Add(path);
                    entries.Add(new RawRepositoryEntry(path, ImmutableArray.CreateRange(linkBytes)));
                    continue;
                }

                if (probe.Directory)
                    throw new InvalidOperationException($"non-regular repository entry {path} is a directory");
                if (!probe.Exists) continue;

                if (probe.Irregular)
                {
                    throw new InvalidOperationException(
                        $"non-regular repository entry {path} is not a plain file");
                }

                probe.BodyFailure?.Throw();
                // The fresh read buffer has no mutable alias; the snapshot owns it.
                entries.Add(new RawRepositoryEntry(path, probe.Body is { } body
                    ? ImmutableCollectionsMarshal.AsImmutableArray(body) : [], ContentWasRead: probe.Body is not null));
            }
        }

        return (entries, links, paths, inspectedDirectories);
    }

    private static IEnumerable<string[]> UntrackedEnumerationScopes(string root, IReadOnlyList<string>? pathspecs)
    {
        // Git can descend through an entire untracked tree even when a shallow
        // glob admits only its parent's immediate files. Expand only that glob's
        // immediate entries; Git still decides ignore rules and untrackedness.
        // Exclusions and other magic retain their single-invocation semantics.
        if (pathspecs is null || pathspecs.Count == 0 || HasOtherPathspecMagic(pathspecs))
        {
            foreach (var scope in EnumerationScopes(pathspecs)) yield return scope;
            yield break;
        }
        var expanded = new List<string>();
        foreach (var pathspec in pathspecs)
        {
            const string glob = ":(glob)";
            var prefix = pathspec.StartsWith(glob, StringComparison.Ordinal) && pathspec.EndsWith("/*", StringComparison.Ordinal)
                ? pathspec[glob.Length..^2] : null;
            if (prefix is null || prefix.IndexOfAny(['*', '?', '[', ']']) >= 0 || !RepoPath.TryCreate(prefix, out _))
            {
                expanded.Add(pathspec);
                continue;
            }
            var directory = new DirectoryInfo(Path.Combine(root, prefix));
            var linkedAncestor = false;
            for (var ancestor = directory.Parent; ancestor is not null && ancestor.FullName != root; ancestor = ancestor.Parent)
                if (ancestor.LinkTarget is not null)
                {
                    linkedAncestor = true;
                    break;
                }
            if (linkedAncestor || !directory.Exists || directory.LinkTarget is not null)
            {
                expanded.Add(pathspec);
                continue;
            }
            foreach (var entry in directory.EnumerateFileSystemInfos())
                if ((entry.Attributes & FileAttributes.Directory) == 0 || entry.LinkTarget is not null)
                    expanded.Add(":(literal)" + prefix + "/" + entry.Name);
        }
        // An empty shallow glob is an empty selection, not an unscoped query.
        if (expanded.Count > 0)
            foreach (var scope in EnumerationScopes(expanded)) yield return scope;
    }

    private static bool HasOtherPathspecMagic(IReadOnlyList<string> pathspecs) =>
        pathspecs.Any(static path => path.StartsWith(':')
            && !path.StartsWith(":(literal)", StringComparison.Ordinal)
            && !path.StartsWith(":(glob)", StringComparison.Ordinal));

    private static IEnumerable<string[]> EnumerationScopes(IReadOnlyList<string>? pathspecs)
    {
        if (pathspecs is null || pathspecs.Count == 0)
        {
            yield return pathspecs is null ? [] : ["--"];
            yield break;
        }

        // Positive path selections form a union. Other Git magic, including
        // exclusions, retains its native single-invocation semantics.
        if (HasOtherPathspecMagic(pathspecs))
        {
            yield return ["--", .. pathspecs];
            yield break;
        }

        var limit = OperatingSystem.IsWindows() ? 16 * 1024 : 64 * 1024;
        var batch = new List<string>();
        var bytes = 0;
        foreach (var path in pathspecs)
        {
            var size = StrictUtf8.GetByteCount(path) + 1 + IntPtr.Size;
            if (batch.Count > 0 && bytes + size > limit)
            {
                yield return ["--", .. batch];
                batch.Clear();
                bytes = 0;
            }
            batch.Add(path);
            bytes += size;
        }
        if (batch.Count > 0) yield return ["--", .. batch];
    }

    // policy-override (#11124): bounds how many file bodies a visiting reader holds at
    // once; not derived from host capacity. Exit: a measured memory/throughput receipt.
    internal const int ProbeWindowPaths = 4096;

    // Below this a window is read inline; tiny repositories gain nothing from workers.
    internal const int ParallelProbeThreshold = 64;

    private sealed class PathProbe(string path, string fullPath)
    {
        internal string Path { get; } = path;
        internal string FullPath { get; } = fullPath;
        internal bool WantsContents { get; set; }
        internal ExceptionDispatchInfo? Failure { get; set; }
        internal ExceptionDispatchInfo? BodyFailure { get; private set; }
        internal string? LinkTarget { get; private set; }
        internal bool Directory { get; private set; }
        internal bool Exists { get; private set; }
        internal bool Irregular { get; private set; }
        internal byte[]? Body { get; private set; }

        // Same lstat-cached FileInfo sequence as the sequential reader; the body read
        // follows its own lstat so each file is observed once, in one place.
        internal void Load()
        {
            if (Failure is not null) return;
            try
            {
                var info = new FileInfo(FullPath);
                var attributes = info.Attributes;
                var present = attributes != (FileAttributes)(-1);
                if (present && (attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is { } target)
                {
                    LinkTarget = target;
                    return;
                }

                if (present && (attributes & FileAttributes.Directory) != 0)
                {
                    Directory = true;
                    return;
                }

                Exists = info.Exists;
                if (!Exists) return;
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                {
                    Irregular = true;
                    return;
                }

                if (!WantsContents) return;
                try
                {
                    Body = File.ReadAllBytes(FullPath);
                }
                catch (Exception exception) { BodyFailure = ExceptionDispatchInfo.Capture(exception); }
            }
            catch (Exception exception)
            {
                Failure = ExceptionDispatchInfo.Capture(exception);
            }
        }
    }

    private static bool IsSupportedMode(string mode) => mode is "100644" or "100755" or "120000";

    private static byte[] ReadLinkBytes(string root, string fullPath, string target)
    {
        // Unix link targets are arbitrary bytes. FileInfo.LinkTarget replaces invalid
        // UTF-8 before returning a string, so re-encoding it would fabricate identity.
        // Windows reparse points store UTF-16; strict encoding preserves that contract.
        if (OperatingSystem.IsWindows()) return StrictUtf8.GetBytes(target);
        var result = BoundedProcessRunner.Run("readlink", [fullPath], root,
            BoundedProcessRunner.HangDetectionBudget, 64 * 1024);
        EnsureSuccess(result);
        var output = result.StandardOutput;
        if (output.Length == 0 || output[^1] != (byte)'\n')
            throw new InvalidOperationException($"readlink emitted invalid output for {fullPath}");
        var bytes = output[..^1]; // readlink appends one LF after the native target bytes.
        try
        {
            _ = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidOperationException($"non-regular repository entry {fullPath}: symlink target must be strict UTF-8", exception);
        }
        return bytes;
    }

    private static byte[] Git(string root, params string[] arguments)
    {
        var result = GitRaw(root, arguments, MaximumGitOutputBytes, default);
        EnsureSuccess(result);
        return result.StandardOutput;
    }

    private static ProcessOutput GitRaw(
        string root,
        IReadOnlyList<string> arguments,
        int maximumOutputBytes,
        ReadOnlyMemory<byte> standardInput) =>
        BoundedProcessRunner.Run(
            "git",
            arguments,
            root,
            TimeSpan.FromSeconds(120),
            maximumOutputBytes,
            standardInput);

    private static void EnsureSuccess(ProcessOutput result)
    {
        if (result.ExitCode == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            StrictUtf8.GetString(result.StandardError).Trim() is { Length: > 0 } error
                ? error
                : "git command failed");
    }

    private static IEnumerable<string> ParseNulStrings(byte[] bytes) =>
        SplitNul(bytes).Select(static item => StrictUtf8.GetString(item));

    private static IEnumerable<byte[]> SplitNul(byte[] bytes)
    {
        var start = 0;
        for (var index = 0; index <= bytes.Length; index++)
        {
            if (index != bytes.Length && bytes[index] != 0)
            {
                continue;
            }

            if (index > start)
            {
                yield return bytes[start..index];
            }

            start = index + 1;
        }
    }
}

internal delegate StreamedProcessOutput<T> GitStreamReader<T>(IReadOnlyList<string> arguments,
    int maximumErrorBytes, ReadOnlyMemory<byte> standardInput,
    Func<Stream, CancellationToken, Task<T>> readStandardOutput);
