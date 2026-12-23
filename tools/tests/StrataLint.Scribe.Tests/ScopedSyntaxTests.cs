using System.Runtime.InteropServices;

namespace StrataLint.Scribe.Tests;

public sealed class ScopedSyntaxTests : IDisposable
{
    private readonly List<GCHandle> handles = [];
    private readonly List<(nint Context, string Message)> errors = [];

    private nint Pin(object value)
    {
        var handle = GCHandle.Alloc(value, GCHandleType.Pinned);
        handles.Add(handle);
        return handle.AddrOfPinnedObject();
    }

    private nint Callback(ScopedSyntax.TextCallback callback)
    {
        handles.Add(GCHandle.Alloc(callback));
        return Marshal.GetFunctionPointerForDelegate(callback);
    }

    private nint Error => Callback((context, text, length) =>
    {
        errors.Add((context, Marshal.PtrToStringUni(text, length)!));
        return 0;
    });

    public void Dispose()
    {
        foreach (var handle in handles) handle.Free();
    }

    [Fact]
    public void CountWritesEightSlotsInConstructorOrderWithinTheSuppliedLengths()
    {
        const string source = "// \0\udfff\nDocumentBlock.Describe.Definition(); DefinitionDsl.Header(); DefinitionDsl.Header();";
        var counts = Enumerable.Repeat(-1, 10).ToArray();
        var result = ScopedSyntax.Count(Pin(source + "DefinitionDsl.LeanTheorem();"), source.Length,
            Pin(counts) + sizeof(int), 8, 0, Error);
        Assert.Equal(0, result);
        Assert.Equal(new[] { -1, 0, 1, 0, 0, 0, 0, 2, 0, -1 }, counts);
        Assert.Empty(errors);
    }

    [Fact]
    public void ScanPreservesCodeUnitsAndOrderAndPassesThroughTheContext()
    {
        const string source = "// search\0\ud800 duplicate\r\n// 𠀀𠀀\r\n// 中";
        var messages = new List<string>();
        var contexts = new List<nint>();
        var emit = Callback((context, text, length) =>
        {
            contexts.Add(context);
            messages.Add(Marshal.PtrToStringUni(text, length)!);
            return 0;
        });
        Assert.Equal(0, ScopedSyntax.Scan(Pin(source + "外"), source.Length, 73, emit, Error));
        Assert.Equal(ScopedScribeAdmission.Scan(source), messages);
        Assert.Equal(3, messages.Count);
        Assert.Contains("\0\ud800", messages[0], StringComparison.Ordinal);
        Assert.Contains("𠀀", messages[1], StringComparison.Ordinal);
        Assert.All(contexts, context => Assert.Equal((nint)73, context));
        Assert.Empty(errors);
    }

    [Fact]
    public void NullWithZeroLengthIsEmptyForBothScanners()
    {
        var counts = Enumerable.Repeat(-1, 8).ToArray();
        Assert.Equal(0, ScopedSyntax.Count(0, 0, Pin(counts), 8, 0, Error));
        Assert.Equal(new int[8], counts);
        Assert.Equal(0, ScopedSyntax.Scan(0, 0, 0, Callback((_, _, _) => 1), Error));
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public void WrongCapacityReportsOnceWithoutWritingAndTheNextCallSucceeds(int capacity)
    {
        var counts = Enumerable.Repeat(-1, 9).ToArray();
        var output = Pin(counts);
        Assert.Equal(2, ScopedSyntax.Count(0, 0, output, capacity, 45, Error));
        Assert.All(counts, value => Assert.Equal(-1, value));
        var failure = Assert.Single(errors);
        Assert.Equal((nint)45, failure.Context);
        Assert.Contains("capacity", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, ScopedSyntax.Count(0, 0, output, 8, 45, Error));
        Assert.Equal(0, counts[0]);
        Assert.Equal(-1, counts[8]);
        Assert.Single(errors);
    }

    [Fact]
    public void InvalidPointersAndLengthsFailBeforeWritingOrEmitting()
    {
        var counts = Enumerable.Repeat(-1, 8).ToArray();
        var output = Pin(counts);
        var calls = 0;
        var emit = Callback((_, _, _) => ++calls);
        Assert.Equal(2, ScopedSyntax.Count(0, 1, output, 8, 0, Error));
        Assert.Equal(2, ScopedSyntax.Count(0, 0, 0, 8, 0, Error));
        Assert.Equal(2, ScopedSyntax.Scan(Pin("中"), -1, 0, emit, Error));
        Assert.Equal(2, ScopedSyntax.Scan(0, 1, 0, emit, Error));
        Assert.Equal(2, ScopedSyntax.Scan(0, 0, 0, 0, Error));
        Assert.Equal(2, ScopedSyntax.Count(0, 0, output, 8, 0, 0));
        Assert.Equal(2, ScopedSyntax.Scan(Pin("中"), 1, 0, emit, 0));
        Assert.All(counts, value => Assert.Equal(-1, value));
        Assert.Equal(0, calls);
        Assert.Equal(5, errors.Count);
        Assert.All(errors, row => Assert.NotEmpty(row.Message));
    }

    [Fact]
    public void CallbackFailureStopsImmediatelyWithoutRetryOrAnotherCallback()
    {
        const string source = "中\n文\n字";
        var input = Pin(source);
        var calls = 0;
        var emit = Callback((_, _, _) => ++calls == 2 ? -1 : 0);
        Assert.Equal(2, ScopedSyntax.Scan(input, source.Length, 0, emit, Error));
        Assert.Equal(2, calls);
        Assert.Empty(errors);
        var failedError = Callback((_, _, _) => ++calls);
        Assert.Equal(2, ScopedSyntax.Scan(0, 1, 0, emit, failedError));
        Assert.Equal(3, calls);
        Assert.Equal(0, ScopedSyntax.Scan(input, source.Length, 0, emit, Error));
        Assert.Equal(6, calls);
    }
}
