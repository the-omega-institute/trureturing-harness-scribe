namespace StrataLint.Scribe;

internal static class DocumentGraphAssembler
{
    internal static IEnumerable<DocumentEdge.TruthAnchor> TruthAnchors(ScribeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Edges.OfType<DocumentEdge.TruthAnchor>().Concat(ImplicitAnchors(document.Content));
    }

    private static IEnumerable<DocumentEdge.TruthAnchor> ImplicitAnchors(BlockSequence blocks)
    {
        foreach (var block in blocks.Items)
        {
            switch (block)
            {
                case DocumentBlock.Paragraph paragraph:
                    foreach (var reference in paragraph.Content.Items.OfType<Inline.GidReference>())
                    {
                        if (reference.Reference.IsFormalDeclaration)
                        {
                            yield return DocumentEdge.TruthAnchor.Create(
                                LeanDeclarationRef.Create(reference.Reference.Value));
                        }
                    }
                    break;
                case DocumentBlock.Section section:
                    foreach (var edge in ImplicitAnchors(section.Content))
                    {
                        yield return edge;
                    }
                    break;
                case DocumentBlock.Describe describe:
                    if (describe.Statement is DescribeStatement.LeanDeclaration lean)
                    {
                        yield return DocumentEdge.TruthAnchor.FromDescribe(lean.Value, describe.Id);
                    }
                    foreach (var edge in ImplicitAnchors(describe.Content))
                    {
                        yield return edge;
                    }
                    break;
            }
        }
    }
}
