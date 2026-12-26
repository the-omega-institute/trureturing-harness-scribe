using System.Runtime.InteropServices;
using static StrataLint.Engine.RawLeanReportArtifact;

namespace StrataLint.Scribe;

internal static class ScopedReportInput
{
    // The signed 32-bit return and one-byte flags match verification/scoped_report.rs.
    internal enum Route
    {
        OmitReport = 1,
        RequireReport = 2,
        ReadReport = 3,
        SelectDefinitions = 4,
        SelectionFailure = 5,
        RequireTargets = 6,
        CheckEmpty = 7,
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate Route Decide(uint targets, [MarshalAs(UnmanagedType.I1)] bool report,
        [MarshalAs(UnmanagedType.I1)] bool ready, [MarshalAs(UnmanagedType.I1)] bool failed, uint paths);

    // A null pointer represents absence. Lengths preserve embedded zeros in
    // pinned UTF-16 strings, including a present, zero-length selection.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private delegate Binding DecideRow(
        string path, int pathLength, string? expected, int expectedLength,
        string? claimed, int claimedLength, string? actual, int actualLength,
        string? selected, int selectedLength, string? singleton, int singletonLength);

    internal sealed class Rows : IDisposable
    {
        private nint library;
        private DecideRow? decide;

        internal Binding Bind(ModuleRow row)
        {
            decide ??= Load<DecideRow>(ref library, "scoped_report_binding_v1");
            Binding Request(string? claimed = null, string? actual = null, string? singleton = null) =>
                decide(row.Path, row.Path.Length, row.ExpectedPath, row.ExpectedPath?.Length ?? 0,
                    claimed, claimed?.Length ?? 0, actual, actual?.Length ?? 0,
                    row.Selected, row.Selected?.Length ?? 0, singleton, singleton?.Length ?? 0);

            var reply = Request();
            if (reply is Binding.UnknownModule or Binding.UnexpectedPath) return reply;
            if (reply != Binding.ReadSource || row.Source is null) throw InvalidReply();

            var claimed = row.ClaimedHash;
            var actual = row.SourceHash;
            reply = Request(claimed, actual);
            if (reply is Binding.StaleSource or Binding.Ordinary) return reply;
            if (reply != Binding.ReadSingleton) throw InvalidReply();

            reply = Request(claimed, actual, row.SingletonHash());
            return reply is Binding.ProtectedMismatch or Binding.Protected ? reply : throw InvalidReply();

            static InvalidDataException InvalidReply() => new("Invalid scoped Report binding.");
        }

        public void Dispose()
        {
            decide = null;
            if (library != 0) NativeLibrary.Free(library);
            library = 0;
        }
    }

    private static T Load<T>(ref nint library, string export) where T : Delegate
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "scribe-scoped-report-" + RuntimeInformation.RuntimeIdentifier);
            if (library == 0) library = NativeLibrary.Load(path);
            var entry = NativeLibrary.GetExport(library, export);
            return Marshal.GetDelegateForFunctionPointer<T>(entry);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidDataException("Could not load the scoped Report decision library.", exception);
        }
    }

    internal static Route Resolve(uint targets, bool report, Func<ScribeDefinitionSelection> select, Decide? decide)
    {
        nint library = 0;
        try
        {
            decide ??= Load<Decide>(ref library, "scoped_report_input_v1");
            var route = decide(targets, report, false, false, 0);
            switch (route)
            {
                case Route.OmitReport:
                    throw new InvalidDataException("omit --report when the Lean target manifest is empty");
                case Route.RequireReport:
                    throw new InvalidDataException("nonempty Lean targets require --report");
                case Route.ReadReport:
                    return route;
                case Route.SelectDefinitions:
                    var selection = select();
                    return decide(targets, report, true, selection.Failure is not null, (uint)selection.Paths.Length) switch
                    {
                        Route.SelectionFailure => throw new InvalidDataException(selection.Failure),
                        Route.RequireTargets => throw new InvalidDataException("selected Scribe definitions require Lean targets"),
                        Route.CheckEmpty => Route.CheckEmpty,
                        _ => throw new InvalidDataException("Invalid scoped Report decision."),
                    };
                default:
                    throw new InvalidDataException("Invalid scoped Report decision.");
            }
        }
        finally
        {
            if (library != 0) NativeLibrary.Free(library);
        }
    }
}
