using System.Collections.Immutable;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe;

// Only the retained modules of the authenticated scoped report belong here.
internal static class ScopedLeanReport
{
    internal sealed record Declaration(
        string NameKey, string Name, string Kind, string TypeSha256, string StatementId,
        ImmutableArray<string> Axioms, bool IncludeInStatement);

    // Material is bound to this module and its original archive for the report lifetime.
    internal sealed record Module(
        ImmutableArray<string> Imports, ImmutableArray<Declaration> Declarations,
        Func<int, string> Material, LeanRefutationEvidence? Refutation,
        byte[]? InformationTemplates, ImmutableArray<string>? InformationRegistrationErrors);

    internal static LeanAxiomReport Create(IReadOnlyDictionary<string, Module> files) =>
        LeanAxiomReport.CreateScoped(files.ToDictionary(
            static pair => pair.Key, static pair => Project(pair.Value), StringComparer.Ordinal));

    private static LeanFileReport Project(Module module)
    {
        var material = module.Material;
        var declarations = module.Declarations.Select((row, index) =>
            new LeanDeclaration(row.Name, row.Kind, row.TypeSha256, row.StatementId, row.Axioms,
                () => material(index))
            {
                NameKey = row.NameKey,
                IncludeInStatement = row.IncludeInStatement,
            }).ToImmutableArray();
        return new LeanFileReport(module.Imports, declarations)
        {
            Refutation = module.Refutation,
            InformationTemplates = module.InformationTemplates is { } bytes ? JsonElement.Parse(bytes) : null,
            InformationRegistrationErrors = module.InformationRegistrationErrors,
        };
    }
}
