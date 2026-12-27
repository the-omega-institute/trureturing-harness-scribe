using System.Collections.Immutable;
using System.Runtime.InteropServices;
using StrataLint.Engine;

namespace StrataLint.Scribe;

// Synchronous transport for the two Rust libraries. The inspector field order
// is the trureturing_proof_findings_v1 ABI. A failed read must never look null.
internal static class ProofRows
{
    internal enum Field { Path, Error, Declarations, Kind, Name, Count, Axiom }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Reader(Field field, int file, int row, int column, out nint text);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Writer(int file, nint text, int length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Decide(int count, Reader read, Writer emit, nint judge);

    internal static ImmutableArray<RuleFinding> Read(LeanAxiomReport report, Decide decide)
    {
        var admission = Environment.GetEnvironmentVariable("TRURETURING_ADMISSION");
        if (string.IsNullOrEmpty(admission) || !Path.IsPathFullyQualified(admission))
            throw new InvalidDataException("Missing installed Admission path.");

        var files = report.Files.ToArray();
        var findings = ImmutableArray.CreateBuilder<RuleFinding>();
        var pin = default(GCHandle);
        nint provider = 0;
        try
        {
            // Both plan runners select the same Admission installation for
            // the whole invocation. Only load its Rust cdylib by absolute path.
            var path = Path.Combine(Path.GetDirectoryName(admission)!, "managed", "trureturing-engineering");
            provider = NativeLibrary.Load(path);
            var judge = NativeLibrary.GetExport(provider, "trureturing_proof_findings_v1");
            if (decide(files.Length, ReadField, Emit, judge) != 0)
                throw new InvalidDataException("Invalid scoped Report proof exchange.");
            return findings.ToImmutable();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidDataException("Could not load the installed Rust proof rules.", exception);
        }
        finally
        {
            if (pin.IsAllocated) pin.Free();
            if (provider != 0) NativeLibrary.Free(provider);
        }

        int ReadField(Field field, int file, int row, int column, out nint text)
        {
            text = 0;
            try
            {
                // Rust copies the preceding UTF-16 span before its next read.
                if (pin.IsAllocated) pin.Free();
                var module = files[file];
                var declarations = module.Value.Declarations;
                if (field == Field.Declarations) return declarations.Length;
                if (field == Field.Count) return declarations[row].Axioms.Length;
                var value = field switch
                {
                    Field.Path => module.Key.Value,
                    Field.Error => module.Value.Error,
                    Field.Kind => declarations[row].Kind,
                    Field.Name => declarations[row].Name,
                    Field.Axiom => declarations[row].Axioms[column],
                    _ => throw new InvalidDataException(),
                };
                if (value is null) return -1;
                pin = GCHandle.Alloc(value, GCHandleType.Pinned);
                text = pin.AddrOfPinnedObject();
                return value.Length;
            }
            catch (Exception)
            {
                return -2; // Exceptions cannot cross a reverse P/Invoke boundary.
            }
        }

        int Emit(int file, nint text, int length)
        {
            try
            {
                if (text == 0 || length < 0) return -1;
                findings.Add(new RuleFinding(files[file].Key.Value, Marshal.PtrToStringUni(text, length)!));
                return 0;
            }
            catch (Exception)
            {
                return -1;
            }
        }
    }
}
