using System.Diagnostics;
using System.Text;

namespace StrataLint.Scribe;

internal sealed class NativeResourceManifest : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly DirectoryInfo temporary;
    private readonly string verifier;

    private NativeResourceManifest(DirectoryInfo temporary, string verifier)
    {
        this.temporary = temporary;
        this.verifier = verifier;
    }

    internal static NativeResourceManifest Build()
    {
        var temp = Directory.CreateTempSubdirectory("scribe-resource-manifest-");
        try
        {
            var source = Path.Combine(temp.FullName, "resource_manifest.rs");
            using (var resource = typeof(NativeResourceManifest).Assembly.GetManifestResourceStream("resource-manifest.rs")
                ?? throw new InvalidOperationException("Missing resource manifest verifier source."))
            using (var output = File.Create(source))
                resource.CopyTo(output);

            var executable = Path.Combine(temp.FullName, OperatingSystem.IsWindows() ? "resource-manifest.exe" : "resource-manifest");
            var compile = new ProcessStartInfo("rustup") { UseShellExecute = false };
            foreach (var arg in new[] { "run", "1.95.0", "rustc", "--edition=2021", "-O", source, "-o", executable })
                compile.ArgumentList.Add(arg);
            using var child = Process.Start(compile)
                ?? throw new InvalidOperationException("Could not start the pinned Rust compiler.");
            child.WaitForExit();
            if (child.ExitCode != 0)
                throw new InvalidOperationException("Resource verification requires Rust 1.95.0.");
            return new NativeResourceManifest(temp, executable);
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            temp.Delete(recursive: true);
            throw new InvalidOperationException("Resource verification requires rustup and Rust 1.95.0.", error);
        }
        catch
        {
            temp.Delete(recursive: true);
            throw;
        }
    }

    public void Dispose() => temporary.Delete(recursive: true);

    // The archive reader supplies the original UTF-8 path identities and measured SHA-256.
    internal bool Accepts(IReadOnlyList<ScribeResourcePackEntry> required,
        IReadOnlyDictionary<string, string> present)
    {
        var start = new ProcessStartInfo(verifier)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        using var child = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start the resource manifest verifier.");
        using (var input = child.StandardInput)
        {
            foreach (var row in required)
                Write(input, "required", row.Path, row.Sha256);
            foreach (var (path, digest) in present)
                Write(input, "present", path, digest);
        }
        child.WaitForExit();
        return child.ExitCode switch
        {
            0 => true,
            1 => false,
            _ => throw new InvalidOperationException("The resource manifest verifier could not read the archive observations."),
        };
    }

    private static void Write(TextWriter target, string kind, string path, string digest)
    {
        var name = Convert.ToHexString(StrictUtf8.GetBytes(path));
        target.WriteLine($"{kind}\t{name}\t{digest}");
    }
}
