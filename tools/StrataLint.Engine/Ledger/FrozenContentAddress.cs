using System.Collections.Immutable;

namespace StrataLint.Engine;

public static class FrozenContentAddress
{
    internal static StatementId ComputeModuleStatementId(
        RepoPath path,
        LeanFileReport report)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(report);
        return ComputeModuleStatementId(
            path,
            CanonicalStatementWriter.DeclarationStatementIds(path, report));
    }

    internal static StatementId ComputeModuleStatementId(
        RepoPath path,
        ImmutableArray<FrozenDeclarationStatement> declarations) =>
        StatementId.Create(FrozenContentHash.Compute(
            FrozenHashDomains.Statement,
            CanonicalStatementWriter.WriteModule(path, declarations).AsSpan()));
}
