using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace StrataLint.Engine;

// One host admission library per scoped report, including all of its literal reads.
internal sealed class ReportGitInventory : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Inventory(int operation, byte[] input, int length, out IntPtr output);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Release(IntPtr output, int length);

    private IntPtr handle;
    private readonly Func<int, byte[], byte[]> invoke;

    internal ReportGitInventory(Func<int, byte[], byte[]> invoke) => this.invoke = invoke;

    private ReportGitInventory(IntPtr library)
    {
        handle = library;
        var run = Marshal.GetDelegateForFunctionPointer<Inventory>(
            NativeLibrary.GetExport(library, "trureturing_git_inventory_v1"));
        var free = Marshal.GetDelegateForFunctionPointer<Release>(
            NativeLibrary.GetExport(library, "trureturing_git_inventory_free_v1"));
        invoke = (op, bytes) =>
        {
            ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
            var size = run(op, bytes, bytes.Length, out var result);
            if (size <= 0 || result == IntPtr.Zero)
                throw size switch
                {
                    -2 => new DecoderFallbackException("git emitted a non-UTF-8 path"),
                    -3 => new InvalidDataException("candidate contains both tracked tools and a tools release pin"),
                    -4 => new IOException("cannot enumerate untracked Git paths"),
                    _ => new InvalidDataException($"Git inventory operation {op} failed ({size})"),
                };
            try
            {
                var data = new byte[size];
                Marshal.Copy(result, data, 0, size);
                return data;
            }
            finally { free(result, size); }
        };
    }

    internal static ReportGitInventory? Open(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Scribe Git inventory requires an absolute library path");
        IntPtr library = IntPtr.Zero;
        try
        {
            library = NativeLibrary.Load(path);
            return new ReportGitInventory(library);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            NativeLibrary.Free(library);
            throw new InvalidDataException($"cannot load Scribe Git inventory {path}: {e.Message}", e);
        }
    }

    public void Dispose() => NativeLibrary.Free(Interlocked.Exchange(ref handle, IntPtr.Zero));

    internal string[][] Scopes(string? root, IReadOnlyList<string>? paths) =>
        JsonSerializer.Deserialize<string[][]>(invoke(0, JsonSerializer.SerializeToUtf8Bytes(new { root, paths })))
        ?? throw new InvalidDataException("missing Git inventory scopes");

    internal string[] Untracked(byte[] bytes) =>
        JsonSerializer.Deserialize<string[]>(invoke(1, bytes))
        ?? throw new InvalidDataException("missing untracked paths");

    internal void RequireStableModes(Dictionary<string, GitIndexEntry> previous,
        Dictionary<string, GitIndexEntry> current)
    {
        var pairs = current.Select(row => new[] { previous.GetValueOrDefault(row.Key)?.Mode, row.Value.Mode });
        if (JsonSerializer.Deserialize<int?>(invoke(2, JsonSerializer.SerializeToUtf8Bytes(pairs))) is int index)
            throw new InvalidOperationException($"git index mode changed during enumeration: {current.Keys.ElementAt(index)}");
    }

    internal string[] Merge(ICollection<string> index, string[] release, List<string> untracked)
    {
        string[] paths = [.. index, .. release, .. untracked];
        var request = JsonSerializer.SerializeToUtf8Bytes(new { paths, tracked = index.Count, pinned = release.Length });
        var order = JsonSerializer.Deserialize<int[]>(invoke(3, request))
            ?? throw new InvalidDataException("missing Git inventory order");
        return Array.ConvertAll(order, i => paths[i]);
    }
}
