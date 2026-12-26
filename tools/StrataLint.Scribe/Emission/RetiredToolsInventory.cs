using System.Buffers.Binary;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using StrataLint.Engine;
using StrataLint.Runtime;

namespace StrataLint.Scribe;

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

    internal static ImmutableArray<string> LeanPaths(string text,
        Func<string[], ReadOnlyMemory<byte>, int, (int ExitCode, byte[] StandardOutput, byte[] StandardError)?>? invoke = null)
    {
        // Send raw UTF-16 units, including isolated surrogates. Even the empty
        // manifest has a header so the child never inherits the caller's stdin.
        var request = new byte[checked(4 + text.Length * 2)];
        BinaryPrimitives.WriteInt32LittleEndian(request, text.Length);
        for (var i = 0; i < text.Length; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(4 + 2 * i), text[i]);

        // Each nonempty range after the first needs a delimiter and a character.
        var limit = (int)Math.Min(int.MaxValue, 4 + 8 * ((text.Length + 1L) / 2));
        invoke ??= static (args, input, maximum) =>
        {
            var result = Run(AppContext.BaseDirectory, args, input, Math.Max(4 * 1024 * 1024, maximum));
            return result is null ? null : (result.ExitCode, result.StandardOutput, result.StandardError);
        };
        if (invoke(["lean-paths"], request, limit) is not
            { ExitCode: 0, StandardError.Length: 0, StandardOutput: var bytes })
            throw new InvalidDataException("Lean path selection failed");
        if (bytes.Length < 4 || bytes.Length > limit || (bytes.Length - 4) % 8 != 0
            || BinaryPrimitives.ReadInt32LittleEndian(bytes) != (bytes.Length - 4) / 8)
            throw new InvalidDataException("invalid Lean path response");

        var paths = ImmutableArray.CreateBuilder<string>((bytes.Length - 4) / 8);
        for (var offset = 4; offset < bytes.Length; offset += 8)
        {
            var start = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
            var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4));
            if (start < 0 || end <= start || end > text.Length)
                throw new InvalidDataException("invalid Lean path range");
            paths.Add(text[start..end]);
        }
        return paths.MoveToImmutable();
    }

    private static ProcessOutput? Run(string root, IReadOnlyList<string> arguments,
        ReadOnlyMemory<byte> standardInput = default, int maximumOutputBytes = 4 * 1024 * 1024)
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
                root, TimeSpan.FromSeconds(15), maximumOutputBytes, standardInput);
        }
        catch (Exception exception) when (exception is Win32Exception or TimeoutException)
        {
            var operation = arguments switch
            {
                ["lean-digest" or "lean-origin"] => "Lean project identity verifier",
                ["lean-paths"] => "Lean path selection",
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
