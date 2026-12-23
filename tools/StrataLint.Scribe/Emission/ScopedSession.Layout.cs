using System.Runtime.InteropServices;
using System.Text;

namespace StrataLint.Scribe;

internal static partial class ScopedSession
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Slice(nint Data, nint Length)
    {
        internal bool Missing => Data == 0 && Length == -1;

        private int Count => Length < 0 || Length > int.MaxValue || (Length != 0 && Data == 0)
            ? throw new ArgumentException("Invalid Scribe slice.")
            : (int)Length;

        internal byte[] Bytes()
        {
            var count = Count;
            var bytes = new byte[count];
            if (count != 0) Marshal.Copy(Data, bytes, 0, count);
            return bytes;
        }

        internal string Text() => new UTF8Encoding(false, true).GetString(Bytes());

        internal IEnumerable<T> Rows<T>() where T : unmanaged
        {
            int count = Count;
            nint stride = Marshal.SizeOf<T>();
            for (var i = 0; i < count; i++)
                yield return Marshal.PtrToStructure<T>(checked(Data + i * stride));
        }

        internal string[] Strings() => Rows<Slice>().Select(static item => item.Text()).ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Pair(Slice Path, Slice Value);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Selection(Slice Root, Slice Files, Slice Index, Slice Changes, Slice Candidates);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Verification(Slice Selected, nint Projection, Slice Modules, Slice Id);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Module(Slice Path, Slice Imports, Slice Declarations, Slice Claim,
        Slice Result, nint Closed, Slice Templates, Slice Errors);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Declaration(Slice NameKey, Slice Name, Slice Kind, Slice TypeSha256,
        Slice StatementId, Slice Axioms, nint Include);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Emission(Slice NodeId, Slice Path, Slice Kind, nint Valid,
        Slice Provenance, Slice Reason);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int DefinitionCallback(nint context, nint path, int pathLength, nint root, int rootLength);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MaterialCallback(nint context, int moduleIndex, int declarationIndex, out Slice result);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int EmissionCallback(nint context, in Emission record);

    private static bool Flag(nint value) => value switch
    {
        0 => false,
        1 => true,
        _ => throw new ArgumentException("Invalid Scribe flag.")
    };

    // A callback may inspect the original UTF-16 code units only until it returns.
    private sealed class PinnedText : IDisposable
    {
        private GCHandle pin;
        internal Slice Value { get; }

        internal PinnedText(string? text)
        {
            if (text is null)
            {
                Value = new Slice(0, -1);
                return;
            }
            pin = GCHandle.Alloc(text, GCHandleType.Pinned);
            Value = new Slice(pin.AddrOfPinnedObject(), text.Length);
        }

        public void Dispose()
        {
            if (pin.IsAllocated) pin.Free();
        }
    }
}
