using System.Collections.Immutable;
using System.Text.Json;
using StrataLint.Engine;
using static StrataLint.Scribe.ScopedLeanReport;

namespace StrataLint.Scribe.Tests;

public sealed class ScopedLeanReportTests
{
    private const string Owner = "D5/S0/Test/Selected.lean";
    private static readonly string Address = "sha256:" + new string('a', 64);
    private static readonly string Id = "sha256:" + new string('b', 64);

    private static Declaration Row(string key, string name) =>
        new(key, name, "theorem", Address, Id, [], false);

    private static LeanFileReport Single(Module module) =>
        Assert.Single(Create(new Dictionary<string, Module> { [Owner] = module }).Files).Value;

    [Fact]
    public void ScopedPathsAndOptionalEvidenceRemainDistinct()
    {
        var empty = Create(new Dictionary<string, Module>());
        Assert.True(empty.IsScoped);
        Assert.Empty(empty.Files);

        var module = new Module([], [], _ => throw new InvalidOperationException(), null, null, null);
        var absent = Single(module);
        Assert.Null(absent.Error);
        Assert.Null(absent.InformationRegistrationErrors);
        Assert.Null(absent.InformationTemplates);
        Assert.Null(absent.Refutation);
        var present = Single(module with { InformationTemplates = "null"u8.ToArray(), InformationRegistrationErrors = [] });
        Assert.Equal(JsonValueKind.Null, present.InformationTemplates?.ValueKind);
        Assert.Empty(present.InformationRegistrationErrors!.Value);

        var payload = """{"text": "π", "v": [true, null]}"""u8.ToArray();
        var evidence = new LeanRefutationEvidence("D5/S0/Test/A.x", "D5/S0/Test/B.x", false);
        var row = Single(module with
        {
            Refutation = evidence, InformationTemplates = payload, InformationRegistrationErrors = ["", "note"],
        });
        Array.Clear(payload);
        Assert.Same(evidence, row.Refutation);
        Assert.Equal("""{"text": "π", "v": [true, null]}""", row.InformationTemplates?.GetRawText());
        Assert.Equal(new[] { "", "note" }, row.InformationRegistrationErrors!.Value);
    }

    [Fact]
    public void CatalogPreservesIdentityAndOriginalDeclarationIndicesWithoutReadingBodies()
    {
        var loads = new List<int>();
        var middleRow = Row("b", "a") with
        {
            Axioms = ["Ax"], IncludeInStatement = true, TypeSha256 = "sha256:" + new string('c', 64),
        };
        var lastRow = Row("c", "z") with { TypeSha256 = "sha256:" + new string('d', 64) };
        var module = new Module(["A", "Z"], [Row("a", "z"), middleRow, lastRow],
            i => { loads.Add(i); return "body" + i; }, null, null, null);
        var report = Create(new Dictionary<string, Module> { [Owner] = module });
        Assert.True(report.IsScoped);
        var path = Assert.Single(report.Files).Key;
        Assert.Equal(Owner, path.Value);
        var catalog = DeclarationCatalog.Create(report);
        Assert.Equal(new[] { "A", "Z" }, catalog.ImportsFor(path));
        var duplicates = catalog.DeclarationsFor(path, "z");
        Assert.Equal(new[] { "a", "c" }, duplicates.Select(d => d.NameKey));
        var first = duplicates[0];
        Assert.False(first.IncludeInStatement);
        Assert.Equal(string.Empty, first.TypeRepresentation);
        Assert.Equal(Address, first.StatementTypeAddress);
        Assert.Equal(Id, first.PrecomputedStatementId);
        var middle = Assert.Single(catalog.DeclarationsFor(path, "a"));
        Assert.Equal(middleRow.TypeSha256, middle.StatementTypeAddress);
        Assert.Equal(lastRow.TypeSha256, duplicates[1].StatementTypeAddress);
        Assert.Equal("Ax", Assert.Single(middle.Axioms));
        Assert.True(middle.IncludeInStatement);
        Assert.Empty(loads);
        Assert.Equal("body2", duplicates[1].Signature.TypeRepresentation);
        Assert.Equal("body1", middle.LoadTypeRepresentation());
        Assert.Equal("body0", first.LoadTypeRepresentation());
        Assert.Equal("body2", duplicates[1].LoadTypeRepresentation());
        Assert.Equal(new[] { 2, 1, 0 }, loads);
    }

    [Fact]
    public void DeferredErrorsBelongToTheOriginalModuleAndDoNotPoisonAnotherReport()
    {
        var calls = 0;
        var failure = new EndOfStreamException("late");
        var module = new Module([], [Row("k", "x")], _ => { calls++; throw failure; }, null, null, null);
        var ok = module with { Material = _ => string.Empty };
        var report = Create(new Dictionary<string, Module> { [Owner] = module, ["D5/Other.lean"] = ok });
        var broken = report.Files.Single(p => p.Key.Value == Owner).Value.Declarations[0];
        Assert.Equal(0, calls);
        Assert.Same(failure, Assert.Throws<EndOfStreamException>(() => broken.LoadTypeRepresentation()));
        Assert.Same(failure, Assert.Throws<EndOfStreamException>(() => broken.Signature));
        Assert.Empty(report.Files.Single(p => p.Key.Value != Owner).Value.Declarations[0].LoadTypeRepresentation());
        Assert.Equal("repaired", Single(module with { Material = _ => "repaired" }).Declarations[0].LoadTypeRepresentation());
        Assert.Equal(1, calls);
    }

    [Fact]
    public void SameAddressKeepsTheBoundSourceAndItsFailureIdentity()
    {
        var failure = new InvalidDataException("bad material");
        var calls = new List<int>();
        var module = new Module([], [Row("a", "x"), Row("b", "y")],
            i => { calls.Add(i); throw failure; }, null, null, null);
        var declarations = Single(module).Declarations;
        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => declarations[1].LoadTypeRepresentation()));
        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => declarations[0].LoadTypeRepresentation()));
        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => declarations[1].LoadTypeRepresentation()));
        Assert.Equal(new[] { 1, 0 }, calls);
    }

    [Fact]
    public void AmbiguityAndSorryPrecedeTheMaterialDelegate()
    {
        var reference = LeanDeclarationRef.Create("D5/S0/Test/Selected.x");
        var row = Row("a", "N.x") with { Axioms = ["sorryAx"] };
        var module = new Module([], [row], _ => throw new IOException("not reached"), null, null, null);
        string Failure(ImmutableArray<Declaration> declarations)
        {
            var report = Create(new Dictionary<string, Module> { [Owner] = module with { Declarations = declarations } });
            return Assert.Throws<InvalidOperationException>(() => LeanReferenceResolver.Resolve(reference, report)).Message;
        }

        Assert.Contains("ambiguously", Failure([row, Row("b", "x")]));
        Assert.Contains("sorryAx", Failure([row]));
        Assert.Contains("does not contain", Failure([]));
    }

    [Fact]
    public void InvalidPathAndCatalogErrorsDoNotRequestStatementText()
    {
        var module = new Module([], [Row("", "")], _ => throw new IOException("not reached"), null, null, null);
        var invalid = Assert.Throws<ArgumentException>(() =>
            Create(new Dictionary<string, Module> { ["../A.lean"] = module }));
        Assert.StartsWith("Invalid or duplicate Lean report path: ../A.lean.", invalid.Message);
        var report = Create(new Dictionary<string, Module> { [Owner] = module });
        Assert.Equal("Lean compiled-artifact report is malformed for " + Owner + ".",
            Assert.Throws<InvalidOperationException>(() => DeclarationCatalog.Create(report)).Message);
    }
}
