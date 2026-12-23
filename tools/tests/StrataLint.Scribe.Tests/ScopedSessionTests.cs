using System.Runtime.InteropServices;
using System.Text;
using static StrataLint.Scribe.ScopedSession;

namespace StrataLint.Scribe.Tests;

public sealed partial class ScopedSessionTests : IDisposable
{
    private readonly List<GCHandle> pins = [];
    private readonly List<(nint Context, string Text)> errors = [];
    private readonly nint[] owned = new nint[1];
    private const string Pilot = "Golden/Projection/statement-projection-pilot-v1.json";
    private const string Expansion = "Golden/Projection/statement-projection-expansion-v1.json";

    private nint Pin(object value)
    {
        var pin = GCHandle.Alloc(value, GCHandleType.Pinned);
        pins.Add(pin);
        return pin.AddrOfPinnedObject();
    }

    private nint Callback(Delegate callback)
    {
        pins.Add(GCHandle.Alloc(callback));
        return Marshal.GetFunctionPointerForDelegate(callback);
    }

    private nint Error => Callback((ScopedSyntax.TextCallback)((context, text, length) =>
    {
        errors.Add((context, Marshal.PtrToStringUni(text, length)!));
        return 0;
    }));

    private Slice ArrayOf<T>(params T[] rows) where T : struct =>
        rows.Length == 0 ? default : new(Pin(rows), rows.Length);

    private Slice Text(string value) => ArrayOf(Encoding.UTF8.GetBytes(value));
    private static Slice Missing => new(0, -1);
    private int Open(Selection request) => Select(Pin(request), 51,
        Callback((DefinitionCallback)((_, _, _, _, _) => 1)), Error, Pin(owned));

    public void Dispose()
    {
        if (owned[0] != 0) Release(owned[0]);
        foreach (var pin in pins) pin.Free();
    }

    [Fact]
    public void TablesUseTheShared64BitLayout()
    {
        Assert.Equal(16, Marshal.SizeOf<Slice>());
        Assert.Equal(32, Marshal.SizeOf<Pair>());
        Assert.Equal(80, Marshal.SizeOf<Selection>());
        Assert.Equal(56, Marshal.SizeOf<Verification>());
        Assert.Equal(120, Marshal.SizeOf<Module>());
        Assert.Equal(104, Marshal.SizeOf<Declaration>());
        Assert.Equal(88, Marshal.SizeOf<Emission>());
    }

    [Fact]
    public void SnapshotErrorsPrecedeChangesAndSelectionAndDoNotTransferAHandle()
    {
        var request = new Selection(Text("."), ArrayOf(new Pair(Text("bad"), ArrayOf((byte)255))),
            default, ArrayOf(Text("../bad")), ArrayOf(Text(Pilot)));
        Assert.Equal(2, Open(request));
        Assert.Equal((nint)0, owned[0]);
        Assert.Equal(((nint)51, "Repository file must be strict UTF-8: bad."), Assert.Single(errors));
        Assert.Equal(2, Open(request with { Files = default, Changes = default }));
        Assert.Equal((nint)0, owned[0]);
        Assert.Equal("projection manifest is missing: " + Pilot, errors[1].Text);
        Assert.Equal(0, Open(request with { Files = default, Changes = default, Candidates = default }));
        Assert.NotEqual((nint)0, owned[0]);
        Assert.Equal(0, Release(owned[0]));
        owned[0] = 0;
        Assert.Equal(2, Release(0));
    }

    [Fact]
    public void InputRequiresStrictUtf8AndOnlyOptionalSlicesMayBeMissing()
    {
        Slice[] invalid = [Missing, new(0, 1), new(1, -1), new(0, -2),
            new(1, nint.CreateChecked((long)int.MaxValue + 1)), ArrayOf((byte)0xc0, (byte)0x80)];
        foreach (var root in invalid)
        {
            Assert.Equal(2, Open(new Selection(root, default, default, default, default)));
            Assert.Equal((nint)0, owned[0]);
        }
        Assert.Equal(invalid.Length, errors.Count);
        Assert.Equal(2, Open(new Selection(Text("."), ArrayOf(new Pair(Text("a"), new(1, -1))),
            default, default, default)));
        Assert.Equal(2, Open(new Selection(Text("."), default, default, Missing, default)));
        Assert.Equal(0, Open(new Selection(Text("."),
            ArrayOf(new Pair(Text("a"), Missing), new Pair(Text("b"), default)),
            ArrayOf(new Pair(Text("a"), Missing), new Pair(Text("b"), Text("100644"))), default, default)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalUsesTheOriginalSnapshotAndChangesAfterInputBuffersAreReused(bool deleted)
    {
        var body = """
            {"schema":"report-producer-scope-v2","registration":"lean-report-inputs.json","scope":"scribe-content","projects":[]}
            """u8.ToArray();
        var files = ArrayOf(new Pair(Text("Meta/ReportProducers/scribe-content.json"), ArrayOf(body)),
            new Pair(Text("Meta/engineering-projects.json"), Text("""
                {"version":1,"projects":[],"historical_projects":[],"rule_build_inputs":[]}
                """)),
            new Pair(Text("lean-report-inputs.json"), Text("""
                {"inspector_sources":{"include":[],"exclude":[]},"producer_scopes":{
                  "lean-report":{"include":[],"exclude":[]},
                  "scribe-content":{"include":[{"pattern":"Blueprint/Gone.scribe.cs","optional":true}],"exclude":[]}}}
                """)));
        var change = "Blueprint/Gone.scribe.cs"u8.ToArray();
        Assert.Equal(0, Open(new Selection(Text("."), files, default,
            deleted ? ArrayOf(ArrayOf(change)) : default, default)));
        Array.Clear(body);
        Array.Clear(change);
        int[] result = [-1, 41];
        Assert.Equal(0, Local(owned[0], 0, Error, Pin(result)));
        Assert.Equal(new[] { deleted ? 1 : 0, 41 }, result);
        Assert.Empty(errors);
    }

    [Fact]
    public void DefinitionRowsAnnounceEmptyAndNonemptyPathsBeforeTheirRootsAndStopOnFailure()
    {
        var seen = new List<(nint Context, string Path, string? Root)>();
        int Emit(nint context, nint path, int length, nint root, int count)
        {
            seen.Add((context, Marshal.PtrToStringUni(path, length)!,
                root == 0 && count == -1 ? null : Marshal.PtrToStringUni(root, count)));
            return seen.Count == 4 ? -1 : 0;
        }
        Assert.Equal(2, SendDefinitions([("Z", []), ("𠀀", ["", "A\0\ud800", "later"])], 42, Emit));
        Assert.Equal(new (nint, string, string?)[]
        {
            (42, "Z", null), (42, "𠀀", null), (42, "𠀀", ""), (42, "𠀀", "A\0\ud800")
        }, seen);
    }

    [Fact]
    public void FixtureCallsUseSavedRootAndStopOnTheFirstRejectedRow()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Encoding.UTF8.GetBytes(root.FullName);
            Assert.Equal(0, Open(new Selection(ArrayOf(path), default, default, default, default)));
            Array.Clear(path);
            var seen = new List<(nint Context, string Value)>();
            var emit = Callback((ScopedSyntax.TextCallback)((context, text, length) =>
            {
                seen.Add((context, Marshal.PtrToStringUni(text, length)!));
                return seen.Count == 1 ? 5 : 0;
            }));
            Assert.Equal(2, Fixtures(owned[0], 8, emit, Error));
            Assert.Contains(Pilot, Assert.Single(errors).Text, StringComparison.Ordinal);
            root.CreateSubdirectory("Golden/Projection");
            File.WriteAllText(Path.Combine(root.FullName, Pilot), """
                {"schema":"statement-projection-pilot-fixture-v1","declarations":[
                  {"name":"A","type":"x","kind":"theorem","source_path":"D5/A.lean"},
                  {"name":"B","type":"y","kind":"theorem","source_path":"D5/B.lean"}]}
                """);
            File.WriteAllText(Path.Combine(root.FullName, Expansion), """
                {"schema":"statement-projection-expansion-fixture-v1","declarations":[]}
                """);
            Assert.Equal(2, Fixtures(owned[0], 8, emit, Error));
            Assert.Single(seen);
            Assert.Equal(0, Fixtures(owned[0], 8, emit, Error));
            Assert.Equal((nint)8, seen[0].Context);
            Assert.Equal(3, seen.Count);
            Assert.Equal(new[] { "D5.A", "D5.B" }, seen.Skip(1).Select(row => row.Value).Order(StringComparer.Ordinal));
            Assert.Single(errors);
        }
        finally { root.Delete(true); }
    }
}
