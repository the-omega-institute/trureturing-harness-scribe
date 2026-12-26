using System.Runtime.InteropServices;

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

    private static Decide Load(ref nint library)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "scribe-scoped-report-" + RuntimeInformation.RuntimeIdentifier);
            library = NativeLibrary.Load(path);
            var entry = NativeLibrary.GetExport(library, "scoped_report_input_v1");
            return Marshal.GetDelegateForFunctionPointer<Decide>(entry);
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
            decide ??= Load(ref library);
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
