using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static partial class ScopedSession
{
    private sealed record State(string Root, RepositorySnapshot Snapshot, RawChangeSet Changes);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int SelectV1(nint requestPtr, nint ctx, nint definition, nint error, nint outHandlePtr) =>
        Select(requestPtr, ctx, definition, error, outHandlePtr);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int LocalV1(nint handle, nint ctx, nint error, nint outBoolPtr) =>
        Local(handle, ctx, error, outBoolPtr);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int FixturesV1(nint handle, nint ctx, nint emit, nint error) =>
        Fixtures(handle, ctx, emit, error);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int VerifyV1(nint handle, nint requestPtr, nint ctx, nint material, nint emit, nint error) =>
        Verify(handle, requestPtr, ctx, material, emit, error);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int ReleaseV1(nint handle) => Release(handle);

    internal static int Select(nint requestPtr, nint ctx, nint definition, nint error, nint outHandlePtr)
    {
        if (error == 0) return 2;
        try
        {
            ArgumentOutOfRangeException.ThrowIfZero(outHandlePtr);
            Marshal.WriteIntPtr(outHandlePtr, 0);
            ArgumentOutOfRangeException.ThrowIfZero(requestPtr);
            var callback = Marshal.GetDelegateForFunctionPointer<DefinitionCallback>(definition);
            var request = Marshal.PtrToStructure<Selection>(requestPtr);
            var root = request.Root.Text();
            var files = request.Files.Rows<Pair>().Select(static file =>
                (file.Path.Text(), file.Value.Missing ? null : file.Value.Bytes()));
            var index = request.Index.Rows<Pair>().Select(static row =>
                (row.Path.Text(), row.Value.Missing ? null : row.Value.Text()));
            var (snapshot, changes) = ScopedScribeInputs.Create(files, index, request.Changes.Strings());
            var rows = ScopedScribeInputs.Select(root, snapshot, changes, request.Candidates.Strings());
            if (SendDefinitions(rows, ctx, callback) != 0) return 2;

            // Nothing borrowed from the selection request survives the call.
            var owner = GCHandle.Alloc(new State(root, snapshot, changes));
            try
            {
                Marshal.WriteIntPtr(outHandlePtr, GCHandle.ToIntPtr(owner));
            }
            catch
            {
                owner.Free();
                throw;
            }
            return 0;
        }
        catch (Exception exception)
        {
            return ScopedSyntax.Report(ctx, error, exception);
        }
    }

    internal static int SendDefinitions((string Path, string[] Roots)[] rows, nint ctx, DefinitionCallback callback)
    {
        foreach (var (path, roots) in rows)
        {
            using var name = new PinnedText(path);
            if (callback(ctx, name.Value.Data, path.Length, 0, -1) != 0) return 2;
            foreach (var root in roots)
            {
                using var module = new PinnedText(root);
                if (callback(ctx, name.Value.Data, path.Length, module.Value.Data, root.Length) != 0) return 2;
            }
        }
        return 0;
    }

    private static State Session(nint handle) => GCHandle.FromIntPtr(handle).Target as State
        ?? throw new ArgumentException("Invalid Scribe session.");

    internal static int Local(nint handle, nint ctx, nint error, nint outBoolPtr)
    {
        if (error == 0) return 2;
        try
        {
            ArgumentOutOfRangeException.ThrowIfZero(outBoolPtr);
            var state = Session(handle);
            var affected = ScopedScribeInputs.Local(state.Snapshot, state.Changes);
            Marshal.WriteInt32(outBoolPtr, affected ? 1 : 0);
            return 0;
        }
        catch (Exception exception)
        {
            return ScopedSyntax.Report(ctx, error, exception);
        }
    }

    internal static int Fixtures(nint handle, nint ctx, nint emit, nint error)
    {
        if (error == 0) return 2;
        try
        {
            var state = Session(handle);
            var callback = Marshal.GetDelegateForFunctionPointer<ScopedSyntax.TextCallback>(emit);
            foreach (var module in ScopedScribeInputs.Fixtures(state.Root))
                if (ScopedSyntax.Send(callback, ctx, module) != 0) return 2;
            return 0;
        }
        catch (Exception exception)
        {
            return ScopedSyntax.Report(ctx, error, exception);
        }
    }

    internal static int Release(nint handle)
    {
        try
        {
            GCHandle.FromIntPtr(handle).Free();
            return 0;
        }
        catch (Exception)
        {
            return 2;
        }
    }
}
