using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StrataLint.Scribe;

internal static class ScopedSyntax
{
    private const int CountWidth = 8;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int TextCallback(nint context, nint utf16, int length);

    // Buffers and callbacks are borrowed for this call only. Lengths count UTF-16 code units.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int CountV1(nint source, int length, nint counts, int capacity, nint context, nint error) =>
        Count(source, length, counts, capacity, context, error);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int ScanV1(nint source, int length, nint context, nint emit, nint error) =>
        Scan(source, length, context, emit, error);

    internal static int Count(nint source, int length, nint counts, int capacity, nint context, nint error)
    {
        if (error == 0) return 2;
        try
        {
            ArgumentOutOfRangeException.ThrowIfZero(counts);
            ArgumentOutOfRangeException.ThrowIfNotEqual(capacity, CountWidth);
            var values = ScopedScribeAdmission.Count(ReadSource(source, length));
            if (values.Length != CountWidth)
                throw new InvalidOperationException("Expected eight Scribe constructor counts.");
            Marshal.Copy(values, 0, counts, CountWidth);
            return 0;
        }
        catch (Exception exception)
        {
            return Report(context, error, exception);
        }
    }

    internal static int Scan(nint source, int length, nint context, nint emit, nint error)
    {
        if (error == 0) return 2;
        try
        {
            ArgumentOutOfRangeException.ThrowIfZero(emit);
            var callback = Marshal.GetDelegateForFunctionPointer<TextCallback>(emit);
            foreach (var message in ScopedScribeAdmission.Scan(ReadSource(source, length)))
                if (Send(callback, context, message) != 0) return 2;
            return 0;
        }
        catch (Exception exception)
        {
            return Report(context, error, exception);
        }
    }

    private static string ReadSource(nint source, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0) return string.Empty;
        ArgumentOutOfRangeException.ThrowIfZero(source);
        return Marshal.PtrToStringUni(source, length)!;
    }

    internal static int Send(TextCallback callback, nint context, string message)
    {
        var pin = GCHandle.Alloc(message, GCHandleType.Pinned);
        try
        {
            return callback(context, pin.AddrOfPinnedObject(), message.Length);
        }
        finally
        {
            pin.Free();
        }
    }

    internal static int Report(nint context, nint error, Exception exception)
    {
        try
        {
            Send(Marshal.GetDelegateForFunctionPointer<TextCallback>(error), context, exception.Message);
        }
        catch (Exception)
        {
            // Never retry a failed error callback or unwind through the native caller.
        }
        return 2;
    }
}
