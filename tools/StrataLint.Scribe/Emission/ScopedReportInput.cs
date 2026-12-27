using System.Collections.Immutable;
using StrataLint.Engine;
using System.Runtime.InteropServices;
using static StrataLint.Engine.RawLeanReportArtifact;

namespace StrataLint.Scribe;

internal static class ScopedReportInput
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DecideTargets(uint targets);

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

        internal void CheckTargets(uint count)
        {
            var check = Load<DecideTargets>(ref library, "scoped_report_targets_v1");
            switch (check(count))
            {
                case 1: return;
                case 0: throw new InvalidDataException("A scoped Report requires a nonempty Lean target manifest.");
                default: throw new InvalidDataException("Invalid scoped Report decision.");
            }
        }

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

        internal ImmutableArray<RuleFinding> ProofFindings(LeanAxiomReport report) =>
            ProofRows.Read(report, Load<ProofRows.Decide>(ref library, "scoped_report_proof_v1"));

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
}
