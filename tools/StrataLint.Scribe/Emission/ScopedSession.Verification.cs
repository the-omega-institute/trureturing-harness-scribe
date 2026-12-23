using System.Collections.Immutable;
using System.Runtime.InteropServices;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static partial class ScopedSession
{
    internal static int Verify(nint handle, nint requestPtr, nint ctx, nint material, nint emit, nint error)
    {
        if (error == 0) return 2;
        try
        {
            var state = Session(handle);
            ArgumentOutOfRangeException.ThrowIfZero(requestPtr);
            var read = Marshal.GetDelegateForFunctionPointer<MaterialCallback>(material);
            var write = Marshal.GetDelegateForFunctionPointer<EmissionCallback>(emit);
            var request = Marshal.PtrToStructure<Verification>(requestPtr);
            var selected = request.Selected.Strings();
            var projection = Flag(request.Projection);
            var report = ReadReport(request.Modules, ctx, read);
            var result = ScopedScribeAdmission.VerifyScoped(state.Snapshot, report, state.Changes,
                selected, projection, () => SnapshotId(request.Id));
            return SendEmissions(result.DescribeLatexRecords, ctx, write);
        }
        catch (Exception exception)
        {
            return VerificationFailure(ctx, error, exception);
        }
    }

    private static Guid SnapshotId(Slice id)
    {
        if (id.Length != 16) throw new ArgumentException("Expected a 16-byte Scribe snapshot id.");
        return new Guid(id.Bytes());
    }

    internal static int VerificationFailure(nint ctx, nint error, Exception exception)
    {
        if (exception is not ScribeVerificationException { ExitCode: 1 })
            return ScopedSyntax.Report(ctx, error, exception);
        try
        {
            var callback = Marshal.GetDelegateForFunctionPointer<ScopedSyntax.TextCallback>(error);
            return ScopedSyntax.Send(callback, ctx, exception.Message) == 0 ? 1 : 2;
        }
        catch (Exception)
        {
            return 2;
        }
    }

    internal static LeanAxiomReport ReadReport(Slice modules, nint ctx, MaterialCallback read)
    {
        var files = new Dictionary<string, ScopedLeanReport.Module>(StringComparer.Ordinal);
        foreach (var module in modules.Rows<Module>())
        {
            // Bind the original row before Create projects the dictionary into a scoped report.
            var moduleIndex = files.Count;
            var path = module.Path.Text();
            var imports = module.Imports.Strings().ToImmutableArray();
            var declarations = module.Declarations.Rows<Declaration>().Select(static row =>
                new ScopedLeanReport.Declaration(row.NameKey.Text(), row.Name.Text(), row.Kind.Text(),
                    row.TypeSha256.Text(), row.StatementId.Text(), row.Axioms.Strings().ToImmutableArray(),
                    Flag(row.Include))).ToImmutableArray();
            var closed = Flag(module.Closed);
            if (module.Claim.Missing != module.Result.Missing || (module.Claim.Missing && closed))
                throw new ArgumentException("Invalid Scribe refutation evidence.");
            var evidence = module.Claim.Missing ? null
                : new LeanRefutationEvidence(module.Claim.Text(), module.Result.Text(), closed);
            files.Add(path, new ScopedLeanReport.Module(imports, declarations,
                index => ReadMaterial(read, ctx, moduleIndex, index), evidence,
                module.Templates.Missing ? null : module.Templates.Bytes(),
                module.Errors.Missing ? null : module.Errors.Strings().ToImmutableArray()));
        }
        return ScopedLeanReport.Create(files);
    }

    private static string ReadMaterial(MaterialCallback read, nint ctx, int moduleIndex, int declarationIndex)
    {
        var status = read(ctx, moduleIndex, declarationIndex, out var result);
        // The host may reuse the same buffer for the next declaration, including on failure.
        var text = result.Text();
        return status == 0 ? text : throw new InvalidDataException(text);
    }

    internal static int SendEmissions(ImmutableArray<ScribeDescribeLatexRecord> rows, nint ctx, EmissionCallback emit)
    {
        foreach (var row in rows)
        {
            using var nodeId = new PinnedText(row.NodeId);
            using var path = new PinnedText(row.DefinitionPath);
            using var kind = new PinnedText(row.Kind);
            using var provenance = new PinnedText(row.FormulaProvenance);
            using var reason = new PinnedText(row.ProjectionFailureReason);
            var record = new Emission(nodeId.Value, path.Value, kind.Value, row.HasValidLatex ? 1 : 0,
                provenance.Value, reason.Value);
            if (emit(ctx, in record) != 0) return 2;
        }
        return 0;
    }
}
