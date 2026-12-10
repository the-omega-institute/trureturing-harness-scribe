using System.Diagnostics;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ReheadTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("resume-brief-").FullName;
    private const string Anchor = "The independent pre-freeze mirror checked that head and approved it.";
    private static readonly string Previous = new('0', 40);
    private static readonly string Next = new('a', 40);
    private string Head => Path.Combine(root, "head");
    private string Rest => Path.Combine(root, "rest");

    private (int Code, string Output, string Error) Run(string target = "out", string? next = null)
    {
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_REHEAD_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] { "rehead", "head", "rest", target, Previous, next ?? Next, "rework round Ω" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Fact]
    public void ReplacesEveryOldHeadAndJoinsRestWithoutAddingASeparator()
    {
        File.WriteAllText(Head, Previous + "\r\n" + Previous + Anchor);
        File.WriteAllText(Rest, "tail😀");
        var run = Run();
        Assert.True(run.Code==0, run.Error);
        Assert.Equal($"REHEAD_OK 2 {Next}\n", run.Output);
        string head = Next + "\n" + Next + $"The independent pre-freeze mirror (rework round Ω) approves head `{Next}`.";
        Assert.Equal(head,File.ReadAllText(Head));
        Assert.Equal(head+"tail😀",File.ReadAllText(Path.Combine(root,"out")));
    }

    [Fact]
    public void ReadRestPrecedesValidationAndAmbiguousAnchorsPreserveTheHead()
    {
        string original = Previous + " " + Anchor + " " + Anchor;
        File.WriteAllText(Head,original);
        Assert.Equal(11, Run(next:"bad").Code);
        File.WriteAllText(Rest,"rest");
        Assert.Equal(13, Run().Code);
        Assert.Equal(original,File.ReadAllText(Head));
        Assert.False(File.Exists(Path.Combine(root,"out")));
    }

    [Fact]
    public void FailureOnTheSecondWriteLeavesTheFirstWriteInPlace()
    {
        File.WriteAllText(Head,Previous+" "+Anchor);
        File.WriteAllText(Rest,"rest");
        var run=Run("absent/out");
        Assert.Equal(11,run.Code);
        Assert.Empty(run.Output);
        Assert.Contains(Next,File.ReadAllText(Head),StringComparison.Ordinal);
        Assert.DoesNotContain(Previous,File.ReadAllText(Head),StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(root,recursive:true);
}
