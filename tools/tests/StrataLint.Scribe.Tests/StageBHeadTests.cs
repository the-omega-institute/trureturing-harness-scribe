using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class StageBHeadTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("stage-b-head-").FullName;
    private const string Lane = "sample";
    private const string Module = "D5/Example/Settlement";
    private const string Target = "issue **#32**. Settlement: **Proved**. `Problems/sample.md`. `generality: G`";
    private string Head => Path.Combine(root, "briefs/implb-sample-r1.head.md");

    public StageBHeadTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "lanes"));
        Directory.CreateDirectory(Path.Combine(root, "briefs"));
        Git("init", "--quiet");
        Git("remote", "add", "origin", "https://github.com/example/research.git");
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private (int Code, string Output, string Error) Run(string target)
    {
        string json = JsonSerializer.Serialize(new { lane = Lane, title = "Research", worktree = root,
            branch = "lane/math", module = Module, gid = Module + ".result", target_md = target, commit_subject = "Settle" });
        File.WriteAllText(Path.Combine(root, "lanes/sample.json"), json);
        string? issued = Environment.GetEnvironmentVariable("SCRIBE_STAGE_B_HEAD_TEST_COMMAND");
        var info = new ProcessStartInfo(issued ?? "dotnet") {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (issued == null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("stage-b-head");
        info.ArgumentList.Add(Lane);
        info.Environment["OP_SCRATCH"] = root;
        info.Environment["OP_PROVENANCE_MD"] = "Evidence {{lane}} Ω";
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Fact]
    public void ReflectsTheDeliveredModulesGeneralityAndCallerProvenance()
    {
        Directory.CreateDirectory(Path.Combine(root, "D5/Example"));
        File.WriteAllText(Path.Combine(root, Module + ".lean"), "/-\n  generality: E  \n-/\n");
        var result = Run(Target);
        Assert.True(result.Code == 0, result.Error);
        Assert.Equal($"HEAD_OK sample 32 Proved {Module}\n", result.Output);
        string text = File.ReadAllText(Head);
        Assert.Contains("`generality: E`, `utility: none`", text);
        Assert.Contains("Evidence {{lane}} Ω", text);
    }

    [Fact]
    public void DescribesTheRefutationAndTheNamedNote()
    {
        var result = Run(Target.Replace("Proved", "Refuted") + "\n**Library note.** One note for Γ, then another.");
        Assert.True(result.Code == 0, result.Error);
        string text = File.ReadAllText(Head);
        Assert.Contains("freeze the settling refutation", text);
        Assert.Contains("`generality: G`, `utility: kind=certified-instance; basis=refutes=…`", text);
        Assert.Contains("the Library note for Γ (check", text);
        Assert.Contains("The designated refutation `result` is exempt", text);
    }

    [Fact]
    public void MissingDossierOrSettlementPreservesPreviousHead()
    {
        File.WriteAllText(Head, "prior head");
        var missingDossier = Run(Target.Replace("Problems/sample.md", "missing"));
        Assert.Equal(13, missingDossier.Code);
        Assert.Contains("NO_DOSSIER_NAME", missingDossier.Error);
        Assert.Equal(13, Run(Target.Replace("Settlement:", "Outcome:")).Code);
        Assert.Equal("prior head", File.ReadAllText(Head));
    }

    public void Dispose() => Directory.Delete(root, true);
}
