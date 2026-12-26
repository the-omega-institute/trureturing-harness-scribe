using System.Buffers.Binary;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using StrataLint.Engine;
using StrataLint.Runtime;

namespace StrataLint.Scribe;

internal sealed record ReleaseExpansion(ImmutableArray<string> Retained, int PinIndex);

internal sealed record AffectedSelection(ImmutableArray<string> Explicit, ReleaseExpansion? Expansion)
{
    internal RawChangeSet SemanticChanges(Func<IEnumerable<string>> compareArchive)
    {
        if (Expansion is null) return RawChangeSet.Create(Explicit);

        // Validate the complete ordered input, including collisions with the pin.
        // Only then can the native index be applied to the retained prefix.
        var expanded = RawChangeSet.Create([.. Expansion.Retained, .. compareArchive()]);
        return RawChangeSet.CreateWithKinds(expanded.Entries.RemoveAt(Expansion.PinIndex)
            .Select(change => (change.Path.Value, change.Kind)));
    }
}

internal static class RetiredToolsInventory
{
    internal static IReadOnlySet<string>? UnchangedModules(string root, string? digest, RepositorySnapshot snapshot,
        PublishedLeanProject.Inputs? lean, RawChangeSet changes, ImmutableArray<string> explicitPaths,
        Func<string, IReadOnlyList<string>, ReadOnlyMemory<byte>, bool>? decide = null)
    {
        if (digest is null || lean?.InspectorModules is not { } files || explicitPaths.IsDefault
            || explicitPaths.Any(ToolsRelease.IsTool) || snapshot.PathInventory.IsDefault
            || snapshot.PathInventory.Any(entry => ToolsRelease.IsTool(entry.Path) || entry.Path == ToolsRelease.PinPath))
            return null;

        // PublishedLeanProject has authenticated the installed path list and its file and mode digest.
        // Bind the registration itself as well, including the selected distribution and source rules.
        using var receipt = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in new[] { PublishedLeanProject.ProfilePath, PublishedLeanProject.ManifestPath,
            PublishedLeanProject.InspectorModulesManifest, ReportProducerScope.InputManifest })
        {
            if (changes.ContainsPath(path) || !snapshot.TryGetFile(path, out var file) || !file.ContentWasRead
                || !snapshot.PathInventory.Any(entry => entry.Path == path && entry.IndexMode == "100644"
                    && entry.EffectiveMode == "100644" && entry.State == "regular"))
                return null;
            receipt.AppendData(Encoding.UTF8.GetBytes(path + "\0"));
            receipt.AppendData(SHA256.HashData(file.RawBytes.AsSpan()));
        }
        // Keep both observations for each authenticated path in the same frame.
        var facts = new byte[checked(files.Count * 2)];
        var offset = 0;
        foreach (var path in files)
        {
            facts[offset++] = Convert.ToByte(changes.ContainsPath(path));
            facts[offset++] = Convert.ToByte(lean.ModuleSources.TryGetFile(path, out _));
        }
        decide ??= static (directory, args, input) => Run(directory, args, input)
            is { ExitCode: 0, StandardOutput.Length: 0, StandardError.Length: 0 };
        return decide(root, ["unchanged", digest, Convert.ToHexStringLower(receipt.GetHashAndReset()),
            files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)], facts)
            ? files : null;
    }

    internal static (int ExitCode, byte[] StandardOutput, byte[] StandardError)? VerifyIdentity(string operation, byte[] request)
    {
        var result = Run(AppContext.BaseDirectory, [operation], request);
        return result is null ? null : (result.ExitCode, result.StandardOutput, result.StandardError);
    }

    internal delegate (int ExitCode, byte[] StandardOutput, byte[] StandardError)? PathRequest(
        string[] arguments, ReadOnlyMemory<byte> input, int limit);

    private static readonly UTF8Encoding StrictText = new(false, true);

    private static void WritePath(BinaryWriter writer, string path)
    {
        var bytes = StrictText.GetBytes(path);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    internal readonly record struct DefinitionRequest(byte Kind, string Path, string? Source = null);

    private static ReadOnlySpan<byte> DefinitionReply(string operation, MemoryStream input, int limit)
    {
        var reply = Run(AppContext.BaseDirectory, ["lean-definitions", operation],
            input.GetBuffer().AsMemory(0, (int)input.Length), Math.Max(4 * 1024 * 1024, limit));
        if (reply is not { ExitCode: 0, StandardError.Length: 0, StandardOutput: var bytes }
            || bytes.Length > limit)
            throw new InvalidDataException("Scribe definition selection failed");
        return bytes;
    }

    private static int ReadWord(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < sizeof(int)) throw new InvalidDataException("missing definition response field");
        var value = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        bytes = bytes[sizeof(int)..];
        return value;
    }

    private static string ReadDefinitionPath(ref ReadOnlySpan<byte> bytes)
    {
        var length = ReadWord(ref bytes);
        if (length <= 0 || length > bytes.Length) throw new InvalidDataException("bad definition path length");
        var path = StrictText.GetString(bytes[..length]);
        bytes = bytes[length..];
        if (Path.IsPathRooted(path) || path.Contains('\0') || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException("invalid relative definition path");
        return path;
    }

    internal static DefinitionRequest[] DefinitionRequests(string operation, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return [];
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(paths.Count);
        foreach (var path in paths) WritePath(writer, path);
        // Each input contributes at most two paths and fixed framing and suffix bytes.
        var limit = checked((int)Math.Min(int.MaxValue, 2 * input.Length + 32L * paths.Count));
        var bytes = DefinitionReply(operation, input, limit);
        var requests = new DefinitionRequest[paths.Count];
        for (int i = 0; i < requests.Length; ++i)
        {
            if (bytes.IsEmpty) throw new InvalidDataException("missing definition response");
            var kind = bytes[0];
            bytes = bytes[1..];
            requests[i] = kind switch
            {
                0 => new(0, ""),
                1 when operation != "pairs" => new(1, ReadDefinitionPath(ref bytes)),
                2 when operation == "changes" => new(2, ReadDefinitionPath(ref bytes)),
                3 when operation == "pairs" => new(3, ReadDefinitionPath(ref bytes), ReadDefinitionPath(ref bytes)),
                _ => throw new InvalidDataException("invalid definition response")
            };
        }
        if (!bytes.IsEmpty) throw new InvalidDataException("trailing definition response");
        return requests;
    }

    internal static IEnumerable<string> PairedDefinitions(RepositorySnapshot snapshot, ImmutableArray<string> paths)
    {
        var pairs = DefinitionRequests("pairs", paths).Where(row => row.Kind == 3).ToArray();
        if (pairs.Length == 0) return [];
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(pairs.Length);
        foreach (var pair in pairs)
            writer.Write((byte)((snapshot.TryGetFile(pair.Source!, out _) ? 1 : 0)
                | (snapshot.TryGetFile(pair.Path, out _) ? 2 : 0)));
        var bytes = DefinitionReply("guard", input, sizeof(int));
        var index = ReadWord(ref bytes);
        if ((uint)index > pairs.Length) throw new InvalidDataException("invalid definition pair index");
        if (index < pairs.Length)
            throw new InvalidDataException("Blueprint markdown has no matching .scribe.cs source: " + pairs[index].Path);
        return pairs.Select(pair => pair.Source!);
    }

    internal static ImmutableArray<string> PresentDefinitions(List<(string Path, bool Exists)> files)
    {
        if (files.Count == 0) return [];
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(files.Count);
        foreach (var file in files)
        {
            writer.Write(file.Exists);
            WritePath(writer, file.Path);
        }
        var bytes = DefinitionReply("present", input, checked((files.Count + 1) * sizeof(int)));
        var count = ReadWord(ref bytes);
        if ((uint)count > files.Count || bytes.Length != count * sizeof(int))
            throw new InvalidDataException("invalid definition count");
        var result = ImmutableArray.CreateBuilder<string>(count);
        for (int i = 0; i < count; ++i)
        {
            var index = ReadWord(ref bytes);
            if ((uint)index >= files.Count || !files[index].Exists
                || (i > 0 && string.CompareOrdinal(result[i - 1], files[index].Path) >= 0))
                throw new InvalidDataException("invalid definition index");
            result.Add(files[index].Path);
        }
        return result.MoveToImmutable();
    }

    internal static Func<string, bool> LeanBodies(string mode, RawChangeSet? changes,
        IReadOnlyList<string> inventory)
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(changes?.Paths.Length ?? 0);
        writer.Write(inventory.Count);
        if (changes is not null)
            foreach (var path in changes.Paths) WritePath(writer, path.Value);
        foreach (var path in inventory) WritePath(writer, path);
        var reply = Run(AppContext.BaseDirectory, ["lean-bodies", mode],
            input.GetBuffer().AsMemory(0, (int)input.Length), Math.Max(4 * 1024 * 1024, inventory.Count));
        if (reply is not { ExitCode: 0, StandardError.Length: 0, StandardOutput: var selected }
            || selected.Length != inventory.Count || selected.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)1))
            throw new InvalidDataException("invalid Lean snapshot selection");
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < inventory.Count; ++i)
            if (selected[i] == 1) wanted.Add(inventory[i]);
        return wanted.Contains;
    }

    internal readonly record struct ModuleInfo(byte Kind, string? Name);

    internal static Dictionary<string, ModuleInfo> LeanModules(IEnumerable<string> paths)
    {
        var keys = paths.Distinct(StringComparer.Ordinal).ToArray();
        var results = new Dictionary<string, ModuleInfo>(StringComparer.Ordinal);
        if (keys.Length == 0) return results;
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(keys.Length);
        foreach (var path in keys) WritePath(writer, path);
        var limit = checked((int)input.Length + keys.Length);
        var reply = Run(AppContext.BaseDirectory, ["lean-modules"],
            input.GetBuffer().AsMemory(0, (int)input.Length), Math.Max(4 * 1024 * 1024, limit));
        if (reply is not { ExitCode: 0, StandardError.Length: 0, StandardOutput: var bytes }
            || bytes.Length > limit)
            throw new InvalidDataException("Lean module mapping failed");
        var remaining = bytes.AsSpan();
        foreach (var path in keys)
        {
            if (remaining.IsEmpty || remaining[0] > 6)
                throw new InvalidDataException("invalid Lean module kind");
            var kind = remaining[0];
            remaining = remaining[1..];
            if (kind == 0) continue;
            string? name = null;
            if (kind != 6)
            {
                if (remaining.Length < 4)
                    throw new InvalidDataException("missing Lean module length");
                var length = BinaryPrimitives.ReadInt32LittleEndian(remaining);
                remaining = remaining[4..];
                if ((uint)length > (uint)remaining.Length || remaining[..length].Contains((byte)0))
                    throw new InvalidDataException("invalid Lean module bytes");
                name = StrictText.GetString(remaining[..length]);
                remaining = remaining[length..];
            }
            results.Add(path, new(kind, name));
        }
        if (!remaining.IsEmpty) throw new InvalidDataException("trailing Lean module data");
        return results;
    }

    internal static bool ProjectionRequired(ImmutableArray<RepoPath> changes, IReadOnlySet<string> registered)
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(registered.Count);
        writer.Write(changes.Length);
        foreach (var path in registered) WritePath(writer, path);
        foreach (var path in changes) WritePath(writer, path.Value);
        var reply = Run(AppContext.BaseDirectory, ["lean-projection"],
            input.GetBuffer().AsMemory(0, (int)input.Length));
        return reply switch
        {
            { ExitCode: 0, StandardError.Length: 0, StandardOutput: [0] } => false,
            { ExitCode: 0, StandardError.Length: 0, StandardOutput: [1] } => true,
            _ => throw new InvalidDataException("Lean projection selection failed"),
        };
    }

    // Keep the wire format contiguous on stdin, without allocating a single
    // array large enough for both snapshots. File contents borrow immutable bytes.
    internal sealed class FrozenFrame
    {
        private readonly List<ReadOnlyMemory<byte>> segments = [];
        private System.Buffers.ArrayBufferWriter<byte> buffer = new();

        internal void Write(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer.GetSpan(sizeof(int)), value);
            buffer.Advance(sizeof(int));
        }

        internal void Write(ReadOnlyMemory<byte> bytes)
        {
            if (bytes.Length >= 64 * 1024)
            {
                Flush();
                segments.Add(bytes);
                return;
            }
            bytes.Span.CopyTo(buffer.GetSpan(bytes.Length));
            buffer.Advance(bytes.Length);
            if (buffer.WrittenCount >= 64 * 1024) Flush();
        }

        private void Flush()
        {
            if (buffer.WrittenCount == 0) return;
            segments.Add(buffer.WrittenMemory);
            buffer = new();
        }

        internal IReadOnlyList<ReadOnlyMemory<byte>> Finish()
        {
            Flush();
            return segments;
        }
    }

    internal static byte[] FrozenSelection(string operation, int count, Action<FrozenFrame> write)
    {
        if (count == 0) return [];
        var frame = new FrozenFrame();
        write(frame);
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, count);
        var result = Run(AppContext.BaseDirectory, [operation], prefix,
            Math.Max(4 * 1024 * 1024, count), frame.Finish());
        if (result is not { ExitCode: 0, StandardError.Length: 0, StandardOutput: var reply }
            || reply.Length != count || reply.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)1))
            throw new InvalidDataException("invalid frozen selection response");
        return reply;
    }

    internal static byte[] AffectedModules(ReadOnlyMemory<byte> request, int count)
    {
        var limit = Math.Max(5, checked(count + 1));
        if (Run(AppContext.BaseDirectory, ["lean-consumers"], request, Math.Max(4 * 1024 * 1024, limit)) is not
            { ExitCode: 0, StandardError.Length: 0, StandardOutput: var reply } || reply.Length > limit)
            throw new InvalidDataException("Lean import closure failed");
        return reply;
    }

    internal static ImmutableArray<string> LeanPaths(string text, PathRequest? invoke = null)
    {
        var bytes = RequestPaths(text, ["lean-paths"], 4 + 8 * MaxPaths(text), invoke);
        return ReadRanges(text, bytes);
    }

    internal static AffectedSelection AffectedPaths(string text, bool hasBase, PathRequest? invoke = null)
    {
        ReadOnlySpan<byte> bytes = RequestPaths(text, ["lean-affected", hasBase ? "base" : "no-base"],
            13 + 12 * MaxPaths(text), invoke);
        if (bytes is [1] && !hasBase)
            throw new InvalidDataException("a tools release change requires a base commit");
        if (bytes is [0, .. var direct]) return new(ReadRanges(text, direct), null);
        if (!hasBase || bytes.Length < 13 || bytes[0] != 2)
            throw new InvalidDataException("invalid affected path response");

        var count = BinaryPrimitives.ReadInt32LittleEndian(bytes[1..]);
        if (count <= 0 || count > (bytes.Length - 13) / 8)
            throw new InvalidDataException("invalid affected path count");
        var paths = ReadRanges(text, bytes.Slice(1, 4 + 8 * count));
        var tail = bytes[(5 + 8 * count)..];
        var pin = BinaryPrimitives.ReadInt32LittleEndian(tail);
        var retained = BinaryPrimitives.ReadInt32LittleEndian(tail[4..]);
        if (pin < 0 || pin >= retained || retained > count || tail.Length != 8L + 4L * retained)
            throw new InvalidDataException("invalid affected expansion");

        var prefix = ImmutableArray.CreateBuilder<string>(retained);
        var previous = -1;
        for (var i = 0; i < retained; ++i)
        {
            var index = BinaryPrimitives.ReadInt32LittleEndian(tail[(8 + 4 * i)..]);
            if (index <= previous || index >= count)
                throw new InvalidDataException("invalid affected path index");
            prefix.Add(paths[index]);
            previous = index;
        }
        return new(paths, new(prefix.MoveToImmutable(), pin));
    }

    // Each nonempty range after the first needs a delimiter and a character.
    private static long MaxPaths(string text) => (text.Length + 1L) / 2;

    private static byte[] RequestPaths(string text, string[] arguments, long maximumBytes, PathRequest? invoke)
    {
        // Send raw UTF-16 units, including isolated surrogates. Even the empty
        // manifest has a header so the child never inherits the caller's stdin.
        var request = new byte[checked(4 + text.Length * 2)];
        BinaryPrimitives.WriteInt32LittleEndian(request, text.Length);
        for (var i = 0; i < text.Length; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(4 + 2 * i), text[i]);

        var limit = (int)Math.Min(int.MaxValue, maximumBytes);
        invoke ??= static (args, input, maximum) =>
        {
            var result = Run(AppContext.BaseDirectory, args, input, Math.Max(4 * 1024 * 1024, maximum));
            return result is null ? null : (result.ExitCode, result.StandardOutput, result.StandardError);
        };
        if (invoke(arguments, request, limit) is not
            { ExitCode: 0, StandardError.Length: 0, StandardOutput: var bytes })
            throw new InvalidDataException("Lean path selection failed");
        if (bytes.Length > limit) throw new InvalidDataException("invalid Lean path response");
        return bytes;
    }

    private static ImmutableArray<string> ReadRanges(string text, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || (bytes.Length - 4) % 8 != 0 || (bytes.Length - 4) / 8 > MaxPaths(text)
            || BinaryPrimitives.ReadInt32LittleEndian(bytes) != (bytes.Length - 4) / 8)
            throw new InvalidDataException("invalid Lean path response");

        var paths = ImmutableArray.CreateBuilder<string>((bytes.Length - 4) / 8);
        for (var offset = 4; offset < bytes.Length; offset += 8)
        {
            var start = BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
            var end = BinaryPrimitives.ReadInt32LittleEndian(bytes[(offset + 4)..]);
            if (start < 0 || end <= start || end > text.Length)
                throw new InvalidDataException("invalid Lean path range");
            paths.Add(text[start..end]);
        }
        return paths.MoveToImmutable();
    }

    private static ProcessOutput? Run(string root, IReadOnlyList<string> arguments,
        ReadOnlyMemory<byte> standardInput = default, int maximumOutputBytes = 4 * 1024 * 1024,
        IReadOnlyList<ReadOnlyMemory<byte>>? inputSegments = null)
    {
        var platform = (OperatingSystem.IsLinux(), OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
        {
            (true, _, Architecture.X64) => "linux-x86_64",
            (true, _, Architecture.Arm64) => "linux-aarch64",
            (_, true, Architecture.Arm64) => "macos-aarch64",
            _ => null,
        };
        if (platform is null) return null;
        var executable = Path.Combine(AppContext.BaseDirectory, "tools-release-members-" + platform);
        if (!File.Exists(executable)) return null;
        try
        {
            return BoundedProcessRunner.Run(executable, arguments,
                root, TimeSpan.FromSeconds(15), maximumOutputBytes, standardInput, inputSegments: inputSegments);
        }
        catch (Exception exception) when (exception is Win32Exception or TimeoutException)
        {
            var operation = arguments switch
            {
                ["lean-frozen-files" or "lean-frozen-records"] => "Frozen record selection",
                ["lean-definitions", _] => "Scribe definition selection",
                ["lean-bodies", _] or ["lean-modules"] => "Lean source selection",
                ["lean-projection"] => "Lean projection selection",
                ["lean-consumers"] => "Lean import closure",
                ["lean-digest" or "lean-origin"] => "Lean project identity verifier",
                ["lean-paths"] or ["lean-affected", _] => "Lean path selection",
                _ => "tools release inventory",
            };
            throw new InvalidDataException($"{operation} failed: {exception.Message}", exception);
        }
    }

    internal static ImmutableArray<string>? Read(string root, string digest, bool hasCurrentTools)
    {
        var result = Run(root, [digest, hasCurrentTools ? "present" : "empty"]);
        if (result is null) return null;
        var utf8 = new UTF8Encoding(false, true);
        if (result.ExitCode == 1 && result.StandardOutput.Length == 0 && result.StandardError.Length == 0)
            return null;
        if (result.ExitCode != 0 || result.StandardError.Length != 0)
            throw new InvalidDataException("tools release inventory failed: " + utf8.GetString(result.StandardError).Trim());

        var output = utf8.GetString(result.StandardOutput);
        var paths = output.EndsWith('\n') ? output[..^1].Split('\n') : [];
        if (paths.Length == 0 || paths.Any(path => !ToolsRelease.IsTool(path) || !RepoPath.TryCreate(path, out _))
            || paths.Distinct(StringComparer.Ordinal).Count() != paths.Length)
            throw new InvalidDataException("tools release inventory emitted invalid paths");
        return [.. paths];
    }

    internal static void Write(string archive, string digest, TextWriter output)
    {
        var names = ToolsRelease.ReadArchive(archive, digest, verifyCachedArchive: true).Files.Keys
            .Order(StringComparer.Ordinal).ToArray();
        if (names.Any(path => path.Contains('\r') || path.Contains('\n')))
            throw new InvalidDataException("tools release inventory requires paths without line breaks");

        output.Write(FormattableString.Invariant($"{digest}\t{names.Length}\n"));
        foreach (var name in names)
            output.Write(name + "\n");
    }
}
