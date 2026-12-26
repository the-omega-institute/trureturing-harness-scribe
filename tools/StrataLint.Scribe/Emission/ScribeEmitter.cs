using System.Security.Cryptography;
using StrataLint.Engine;

namespace StrataLint.Scribe;

public static class ScribeEmitter
{
    internal static int EmitPaths(
        string repositoryRoot,
        IEnumerable<string> changedPaths,
        bool check,
        TextWriter output,
        TextWriter error,
        LeanAxiomReport leanReport)
    {
        ArgumentNullException.ThrowIfNull(leanReport);
        return EmitPaths(repositoryRoot, changedPaths, check, output, error, () => leanReport);
    }

    internal static int EmitPaths(
        string repositoryRoot,
        IEnumerable<string> changedPaths,
        bool check,
        TextWriter output,
        TextWriter error,
        Func<LeanAxiomReport> loadLeanReport)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(changedPaths);
        ArgumentNullException.ThrowIfNull(loadLeanReport);
        var changes = changedPaths.ToArray();
        var selection = ScribeDefinitionSelector.Select(repositoryRoot, changes);
        if (!selection.IsSuccess)
        {
            error.WriteLine(selection.Failure);
            return 2;
        }

        var admission = ScribeSdkAdmission.Check(repositoryRoot, selection.Paths);
        if (admission.ExitCode != 0)
        {
            admission.WriteFailure(error);
            return admission.ExitCode;
        }

        if (selection.Paths.IsEmpty)
        {
            output.WriteLine("emitted: 0 changed blueprint(s)");
            return 0;
        }

        var leanReport = loadLeanReport();
        return StatementProjectionFixtureLoader.WithFreshRepositoryRoot(repositoryRoot, () =>
        {
            var results = ScribeScriptHost.ExecuteBatch(repositoryRoot, selection.Paths);
            var failures = results.Where(static result => !result.IsSuccess).ToArray();
            if (failures.Length != 0)
            {
                foreach (var failure in failures)
                    error.WriteLine(failure.Failure);
                return 1;
            }

            // The resource boundary is deliberate: scoped emission consumes the same
            // strongly typed bytes that a release consumer reads.
            var definitions = results
                .Select(static result => ScribeResourceCodec.Decode(
                    ScribeResourceCodec.Encode(result.Definition!),
                    expectedGid: result.Definition!.Document.Header.Gid.Value,
                    expectedSourcePath: result.RelativePath))
                .ToArray();
            return Run(repositoryRoot, check, output, error, leanReport, definitions);
        });
    }

    /// <summary>Checks rendered and tracked markdown formulas in the caller's scope.</summary>
    internal static int CheckMarkdown(
        string repositoryRoot,
        TextWriter output,
        TextWriter error,
        LeanAxiomReport leanReport,
        MarkdownFormulaScope scope,
        IReadOnlyList<DocumentDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(leanReport);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (definitions.Count == 0) scope.Close();
        else
        {
            var status = Run(repositoryRoot, true, TextWriter.Null, error, leanReport, definitions, scope);
            if (status != 0) return status;
        }

        foreach (var finding in scope.Findings)
        {
            error.WriteLine($"markdown red {finding}");
        }

        output.WriteLine(
            $"markdown: judged={scope.Judged} formula(s)={scope.Formulas} "
            + $"red={scope.Findings.Length}");
        return scope.Findings.IsEmpty ? 0 : 1;
    }

    private static int Run(
        string repositoryRoot,
        bool check,
        TextWriter output,
        TextWriter error,
        LeanAxiomReport leanReport,
        IReadOnlyList<DocumentDefinition> suppliedDefinitions,
        MarkdownFormulaScope? markdownScope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(leanReport);
        ArgumentNullException.ThrowIfNull(suppliedDefinitions);

        try
        {
            var declarationCatalog = DeclarationCatalog.Create(leanReport);
            var definitions = suppliedDefinitions
                .Select(definition => definition.ResolveDeclarations(declarationCatalog))
                .ToArray();
            var documents = definitions.Select(static definition => definition.Document).ToArray();
            var census = ReceiptFreeDocumentCatalog.Load(
                repositoryRoot,
                documents,
                tolerateAbsentDocuments: false);
            var graph = DocumentGraphAssembler.Assemble(
                documents,
                declarationCatalog,
                repositoryRoot,
                validateTargets: false);
            if (!graph.Findings.IsEmpty)
            {
                foreach (var finding in graph.Findings)
                    error.WriteLine(
                        $"describe red code={finding.Code} path={finding.Path} message={finding.Message}");
                return 1;
            }
            var wired = documents.Count(document => graph.For(document).Length > 0);
            var graphEdges = documents.SelectMany(document => graph.For(document)).ToArray();
            output.WriteLine(
                $"document graph: receipt-free={census.ReceiptFreeDocumentGids.Count} "
                + $"receipt-bound={census.ReceiptBoundDocumentGids.Count} wired={wired} "
                + $"truth-anchor={graphEdges.OfType<DocumentEdge.TruthAnchor>().Count()} "
                + $"dependency={graphEdges.OfType<DocumentEdge.Dependency>().Count()} "
                + $"narrative={graphEdges.OfType<DocumentEdge.NarrativeReference>().Count()}");
            if (markdownScope is not null)
            {
                var citations = LibraryNoteCatalog.Load(repositoryRoot).Citations;
                markdownScope.Judge(
                    definitions,
                    definition => CanonicalMarkdownWriter.Write(
                        definition.Document,
                        declarationCatalog,
                        citations,
                        graph).AsMemory());
                return 0;
            }

            return EmitVerified(
                repositoryRoot, check, output, error,
                declarationCatalog, definitions, graph);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or FormatException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException)
        {
            error.WriteLine($"emit failed: {exception.Message}");
            return 1;
        }
    }

    private static int EmitVerified(
        string repositoryRoot,
        bool check,
        TextWriter output,
        TextWriter error,
        DeclarationCatalog declarationCatalog,
        IReadOnlyList<DocumentDefinition> definitions,
        DocumentGraph graph)
    {
        var rendered = new List<(DocumentDefinition Definition, byte[] Bytes)>();
        var attestations = new List<ScribeEmissionRecord>();
        var declarationReferences = new HashSet<string>(StringComparer.Ordinal);
        var describeLatexRecords = new List<ScribeDescribeLatexRecord>();
        var citations = LibraryNoteCatalog.Load(repositoryRoot).Citations;
        foreach (var definition in definitions)
        {
            var bytes = CanonicalMarkdownWriter.Write(
                definition.Document,
                declarationCatalog,
                citations,
                graph).ToArray();

            rendered.Add((definition, bytes));
            var gid = definition.Document.Header.Gid.Value;
            var definitionPath = ScribeEmissionAttestation.DefinitionPath(gid);
            var source = File.ReadAllBytes(Path.Combine(repositoryRoot, definitionPath));
            attestations.Add(new ScribeEmissionRecord(
                gid,
                definitionPath,
                ("sha256:" + Convert.ToHexStringLower(SHA256.HashData(source))),
                definition.RelativePath.Value,
                ("sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)))));
            CollectDescribeCapabilities(
                gid,
                definitionPath,
                definition.Document.Content,
                declarationReferences,
                describeLatexRecords);
        }

        ScribeEmissionAttestation.ValidateRecords(attestations.OrderBy(item => item.Gid, StringComparer.Ordinal).ToArray());

        if (check)
        {
            var mismatches = rendered
                .Where(item => !File.Exists(Path.Combine(repositoryRoot, item.Definition.RelativePath.Value))
                    || !File.ReadAllBytes(Path.Combine(repositoryRoot, item.Definition.RelativePath.Value))
                        .AsSpan().SequenceEqual(item.Bytes))
                .Select(item => item.Definition.RelativePath.Value)
                .Order(StringComparer.Ordinal)
                .ToArray();
            foreach (var path in mismatches)
                error.WriteLine($"md mismatch: {path}");
            if (mismatches.Length != 0)
                return 1;
        }

        var writes = 0;
        if (!check)
        {
            foreach (var (definition, expected) in rendered)
            {
                var path = Path.Combine(repositoryRoot, definition.RelativePath.Value);
                var current = File.Exists(path) ? File.ReadAllBytes(path) : [];
                if (current.AsSpan().SequenceEqual(expected))
                {
                    continue;
                }

                var parent = Path.GetDirectoryName(path)
                    ?? throw new InvalidOperationException("Blueprint path has no parent directory.");
                Directory.CreateDirectory(parent);
                File.WriteAllBytes(path, expected);
                writes++;
                output.WriteLine($"wrote: {definition.RelativePath.Value}");
            }
        }

        if (check)
        {
            output.WriteLine($"verified: {definitions.Count} current blueprint render(s)");
        }
        else
        {
            output.WriteLine($"emitted: {writes} changed blueprint(s)");
        }

        ScribeEmissionAttestation.ValidateCapabilities(declarationReferences, describeLatexRecords);
        return 0;
    }

    private static void CollectDescribeCapabilities(
        string documentGid,
        string definitionPath,
        BlockSequence blocks,
        ISet<string> references,
        ICollection<ScribeDescribeLatexRecord> latexRecords)
    {
        foreach (var block in blocks.Items)
        {
            switch (block)
            {
                case DocumentBlock.Section section:
                    CollectDescribeCapabilities(
                        documentGid,
                        definitionPath,
                        section.Content,
                        references,
                        latexRecords);
                    break;
                case DocumentBlock.Describe describe:
                    if (describe.Statement is DescribeStatement.LeanDeclaration declaration)
                    {
                        references.Add(declaration.Value.Value);
                    }
                    latexRecords.Add(new ScribeDescribeLatexRecord(
                        $"{documentGid}#describe/{describe.Id.Value}",
                        definitionPath,
                        DescribeVocabulary.CanonicalName(describe.Kind),
                        describe.Statement is DescribeStatement.FormulaAst
                            || describe.StatementFormula is not null,
                        describe.FormulaProvenance == StatementFormulaProvenance.LeanDerived
                            ? "lean-derived" : "hand-authored",
                        describe.Statement is DescribeStatement.LeanDeclaration lean
                            && StatementProjectionFixtureLoader.Project(lean.Value) is ProjectionOutcome.Unprojectable failed
                                ? failed.Reason : null));
                    CollectDescribeCapabilities(
                        documentGid,
                        definitionPath,
                        describe.Content,
                        references,
                        latexRecords);
                    break;
            }
        }
    }
}
