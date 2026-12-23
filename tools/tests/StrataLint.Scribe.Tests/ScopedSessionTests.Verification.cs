using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using StrataLint.Engine;
using static StrataLint.Scribe.ScopedSession;

namespace StrataLint.Scribe.Tests;

public sealed partial class ScopedSessionTests
{
    private Declaration Row(string name, string key) => new(Text(key), Text(name), Text("theorem"),
        Text("sha256:" + new string('a', 64)), Text("sha256:" + new string('b', 64)), default, 1);

    private Module FileRow(string path, params Declaration[] declarations) =>
        new(Text(path), default, ArrayOf(declarations), Missing, Missing, 0, Missing, Missing);

    private int Check(Verification request, MaterialCallback material) =>
        Verify(owned[0], Pin(request), 67, Callback(material),
            Callback((EmissionCallback)((nint _, in Emission _) => -1)), Error);

    [Fact]
    public void ReportRetainsRawFieldsAndBindsLazyMaterialsToOriginalIndices()
    {
        var seen = new List<(nint, int, int)>();
        var buffer = new byte[40];
        int Read(nint ctx, int module, int declaration, out Slice result)
        {
            seen.Add((ctx, module, declaration));
            var count = Encoding.UTF8.GetBytes(declaration == 1 ? "π\0B" : "C", buffer);
            result = new Slice(Pin(buffer), count);
            return 0;
        }

        var row = Row("same", "key2") with { Include = 0, Axioms = ArrayOf(Text("a"), Text("β")) };
        var first = FileRow("D5/Z.lean", Row("same", "key1"), row) with
        {
            Imports = ArrayOf(Text("Z"), Text("A")),
            Claim = Text("D5/A.x"), Result = Text("D5/Z.y"), Closed = 1,
            Templates = Text("""{"π": [true, null]}"""), Errors = ArrayOf(Text(""), Text("x"))
        };
        var second = FileRow("D5/A.lean", Row("next", "key3"));
        var report = ReadReport(ArrayOf(first, second), 32, Read);
        var z = report.Files.Single(pair => pair.Key.Value == "D5/Z.lean").Value;
        var a = report.Files.Single(pair => pair.Key.Value == "D5/A.lean").Value;
        Assert.Equal(new[] { "Z", "A" }, z.Imports);
        Assert.Equal(new[] { "key1", "key2" }, z.Declarations.Select(d => d.NameKey));
        Assert.True(z.Declarations[0].IncludeInStatement);
        Assert.False(z.Declarations[1].IncludeInStatement);
        Assert.Equal(new[] { "a", "β" }, z.Declarations[1].Axioms);
        Assert.Equal(new LeanRefutationEvidence("D5/A.x", "D5/Z.y", true), z.Refutation);
        Assert.Equal("""{"π": [true, null]}""", z.InformationTemplates?.GetRawText());
        Assert.Equal(new[] { "", "x" }, z.InformationRegistrationErrors!.Value);
        Assert.Null(a.InformationTemplates);
        Assert.Null(a.InformationRegistrationErrors);
        Assert.Null(a.Refutation);
        Assert.Empty(seen);
        Assert.Equal("π\0B", z.Declarations[1].LoadTypeRepresentation());
        Assert.Equal("C", a.Declarations[0].LoadTypeRepresentation());
        Assert.Equal("π\0B", z.Declarations[1].LoadTypeRepresentation());
        Assert.Equal(new (nint, int, int)[] { (32, 0, 1), (32, 1, 0) }, seen);
    }

    [Fact]
    public void ProjectionLoadsOnlyMatchingRowsAndRestoresAfterTheFirstFailure()
    {
        var fixtures = ArrayOf(
            new Pair(Text(Pilot), Text("""
                {"schema":"statement-projection-pilot-fixture-v1","declarations":[
                  {"name":"z","type":"ζ","kind":"theorem","source_path":"D5/Z.lean"},
                  {"name":"a","type":"α","kind":"theorem","source_path":"D5/A.lean"}]}
                """)),
            new Pair(Text(Expansion), Text("""
                {"schema":"statement-projection-expansion-fixture-v1","declarations":[]}
                """)));
        Assert.Equal(0, Open(new Selection(Text("."), fixtures, default, default, default)));
        var modules = ArrayOf(FileRow("D5/Z.lean", Row("z", "1")),
            FileRow("D5/A.lean", Row("unused", "2"), Row("a", "3")));
        var seen = new List<(nint, int, int)>();
        var fail = true;
        int Read(nint ctx, int module, int declaration, out Slice result)
        {
            seen.Add((ctx, module, declaration));
            result = Text(fail ? "late\0错误" : module == 1 ? "α" : "ζ");
            return fail ? 7 : 0;
        }
        var unique = Directory.CreateTempSubdirectory();
        try
        {
            var id = SHA256.HashData(Encoding.UTF8.GetBytes(unique.FullName))[..16];
            var path = Path.Combine(Path.GetTempPath(), "stratalint-snapshot-" + new Guid(id).ToString("N"));
            Assert.False(Directory.Exists(path));
            var request = new Verification(default, 1, modules, ArrayOf(id));
            Assert.Equal(2, Check(request, Read));
            Assert.Equal(((nint)67, "late\0错误"), Assert.Single(errors));
            Assert.Equal(((nint)67, 1, 1), Assert.Single(seen));
            Assert.False(Directory.Exists(path));
            fail = false;
            Assert.Equal(0, Check(request, Read));
            Assert.Equal(new (nint, int, int)[] { (67, 1, 1), (67, 1, 1), (67, 0, 0) }, seen);
            Assert.Single(errors);
            Assert.False(Directory.Exists(path));
        }
        finally { unique.Delete(); }
    }

    [Fact]
    public void InvalidSelectionAndEmptyScopePrecedeTheSnapshotIdAndMaterial()
    {
        Assert.Equal(0, Open(default));
        var calls = 0;
        int Read(nint ctx, int module, int declaration, out Slice result)
        {
            result = default;
            return ++calls;
        }
        var modules = ArrayOf(FileRow("D5/A.lean", Row("a", "a")));
        var request = new Verification(ArrayOf(Text(Pilot)), 1, modules, default);
        Assert.Equal(2, Check(request, Read));
        Assert.Equal("SCRIBE_SCOPE_INVALID: projection manifest is missing: " + Pilot, Assert.Single(errors).Text);
        Assert.Equal(0, Check(new Verification(default, 0, modules, default), Read));
        Assert.Equal(2, Check(request with { Selected = default }, Read));
        Assert.Contains("16-byte", errors[1].Text, StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void InvalidReportFieldsFailBeforeLazyMaterialAndAreNotContentRejections()
    {
        Assert.Equal(0, Open(default));
        var calls = 0;
        int Read(nint ctx, int module, int declaration, out Slice result)
        {
            result = default;
            return ++calls;
        }
        var valid = FileRow("D5/A.lean", Row("a", "1")) with { Errors = default, Templates = Text("null") };
        Module[] invalid =
        [
            valid with { Claim = Text("claim") }, valid with { Result = Text("result") },
            valid with { Closed = 1 }, valid with { Closed = 2 },
            valid with { Templates = default }, valid with { Imports = Missing },
            valid with { Declarations = ArrayOf(Row("x", "2") with { Include = -1 }) }
        ];
        foreach (var module in invalid)
            Assert.Equal(2, Check(new Verification(default, 0, ArrayOf(module), default), Read));
        Assert.Equal(2, Check(new Verification(default, -1, default, default), Read));
        Assert.Equal(invalid.Length + 1, errors.Count);
        Assert.Equal(0, Check(new Verification(default, 0, ArrayOf(valid), default), Read));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void EmissionsKeepUtf16AndOptionalFieldsAndStopWithoutRetry()
    {
        static string? Copy(Slice value) => value.Missing ? null :
            Marshal.PtrToStringUni(value.Data, checked((int)value.Length));
        var rows = new List<(nint, string?, string?, string?, nint, string?, string?)>();
        int Emit(nint ctx, in Emission row)
        {
            rows.Add((ctx, Copy(row.NodeId), Copy(row.Path), Copy(row.Kind),
                row.Valid, Copy(row.Provenance), Copy(row.Reason)));
            return rows.Count == 2 ? -1 : 0;
        }
        var first = new ScribeDescribeLatexRecord("𠀀\0\ud800", "Z", "theorem", false, "orig", null);
        var second = new ScribeDescribeLatexRecord("A", "B", "definition", true, "", "");
        Assert.Equal(2, SendEmissions([first, second, first], 33, Emit));
        Assert.Equal(2, rows.Count);
        Assert.Equal(((nint)33, first.NodeId, "Z", "theorem", (nint)0, "orig", (string?)null), rows[0]);
        Assert.Equal(((nint)33, "A", "B", "definition", (nint)1, "", ""), rows[1]);
        Assert.Equal(0, SendEmissions([second], 0, Emit));
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public void OnlyVerificationContentRejectionCanReturnOneAndTheErrorIsSentOnce()
    {
        var rejection = new ScribeVerificationException(1, "拒绝\0\ud800\n");
        Assert.Equal(1, VerificationFailure(91, Error, rejection));
        Assert.Equal(((nint)91, rejection.Message), Assert.Single(errors));
        Assert.Equal(2, VerificationFailure(91, Error, new ScribeVerificationException(2, "sdk")));
        Assert.Equal(2, VerificationFailure(91, Error, new InvalidDataException("early")));
        Assert.Equal(new[] { rejection.Message, "sdk", "early" }, errors.Select(row => row.Text));
        var calls = 0;
        var refused = Callback((ScopedSyntax.TextCallback)((_, _, _) => ++calls));
        Assert.Equal(2, VerificationFailure(91, refused, rejection));
        Assert.Equal(1, calls);
    }
}
