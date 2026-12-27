using System.Collections.Immutable;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal sealed record DescribeNodeStats(
    int Total,
    int FormulaContentSlots,
    int FormulaStatements,
    int LeanStatements,
    ImmutableSortedDictionary<string, int> ByKind,
    ImmutableSortedDictionary<string, int> ByProvenance);

internal static class DescribeReport
{
    internal static ImmutableArray<DescribeRedFinding> Validate(
        string repositoryRoot,
        DocumentDefinition definition,
        LeanAxiomReport leanReport,
        DeclarationCatalog declarationCatalog,
        LibraryNoteCatalogInspection libraryInspection,
        ProblemCandidateCatalogInspection problemInspection)
    {
        var findings = DescribeRepositoryValidator.Validate(
            repositoryRoot,
            [definition.Document],
            leanReport,
            libraryInspection,
            declarationCatalog,
            problemInspection,
            singleDocument: true);
        if (!findings.IsEmpty) return findings;

        var document = definition.Document.ResolveDeclarations(declarationCatalog);
        return DescribeContentGovernance.Validate(
            repositoryRoot,
            [document],
            CountNodes(document.Content),
            libraryInspection,
            [definition.SourcePath]);
    }

    // Governance compares these counts with its own traversal of the resolved document.
    private static DescribeNodeStats CountNodes(BlockSequence content)
    {
        var byKind = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var byProvenance = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var formulaContentSlots = 0;
        var formulaStatements = 0;
        var leanStatements = 0;

        Visit(content);
        return new DescribeNodeStats(
            formulaStatements + leanStatements,
            formulaContentSlots,
            formulaStatements,
            leanStatements,
            byKind.ToImmutable(),
            byProvenance.ToImmutable());

        void Visit(BlockSequence blocks)
        {
            foreach (var block in blocks.Items)
            {
                switch (block)
                {
                    case DocumentBlock.Paragraph paragraph:
                        foreach (var inline in paragraph.Content.Items)
                            if (inline is Inline.InlineFormula) formulaContentSlots++;
                        break;
                    case DocumentBlock.DisplayFormula:
                        formulaContentSlots++;
                        break;
                    case DocumentBlock.Section section:
                        Visit(section.Content);
                        break;
                    case DocumentBlock.Describe describe:
                        var kind = DescribeVocabulary.CanonicalName(describe.Kind);
                        var provenance = DescribeVocabulary.CanonicalName(describe.ProvenanceKind);
                        byKind[kind] = byKind.GetValueOrDefault(kind) + 1;
                        byProvenance[provenance] = byProvenance.GetValueOrDefault(provenance) + 1;
                        if (describe.Statement is DescribeStatement.FormulaAst) formulaStatements++;
                        else leanStatements++;
                        Visit(describe.Content);
                        break;
                }
            }
        }
    }
}
