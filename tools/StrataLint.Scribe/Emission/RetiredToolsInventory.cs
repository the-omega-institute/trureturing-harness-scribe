using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using StrataLint.Engine;
using StrataLint.Runtime;

namespace StrataLint.Scribe;

internal static class RetiredToolsInventory
{
    internal static ImmutableArray<string>? Read(string root, string digest, bool hasCurrentTools)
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
        ProcessOutput result;
        try
        {
            result = BoundedProcessRunner.Run(executable, [digest, hasCurrentTools ? "present" : "empty"],
                root, TimeSpan.FromSeconds(15), 4 * 1024 * 1024);
        }
        catch (Exception exception) when (exception is Win32Exception or TimeoutException)
        {
            throw new InvalidDataException($"tools release inventory failed: {exception.Message}", exception);
        }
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
