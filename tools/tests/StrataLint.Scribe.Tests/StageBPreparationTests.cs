using System.Diagnostics;
using System.Text.Json;
using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class StageBPreparationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("stage-b-").FullName;
    private const string Mirror = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Judge = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private string Briefs => Path.Combine(root,"scratch","briefs");
    private string Filled => Path.Combine(Briefs,"impl-op-w1-q.stageB.filled.md");

    public StageBPreparationTests()
    {
        using var init = Process.Start(new ProcessStartInfo("git","init --quiet") {WorkingDirectory=root})!;
        init.WaitForExit();
        Assert.Equal(0,init.ExitCode);
        Directory.CreateDirectory(Briefs);
        string lanes=Directory.CreateDirectory(Path.Combine(root,"scratch","lanes")).FullName;
        File.WriteAllText(Path.Combine(lanes,"q.json"), JsonSerializer.Serialize(new
        {
            lane="q",title="Review λ",worktree=".",branch="test/q",module="D5/Example",gid="D5/Example.result",
            target_md=" The actual target. ",commit_subject="Deliver the target"
        }));
        File.WriteAllText(Path.Combine(Briefs,"impl-op-w1-q.stageB.md"),"Before\n<<MIRROR_FIXES>>\nAfter\n");
        File.WriteAllText(Path.Combine(Briefs,"scoped-doors-block.md"),"\nSession block\n");
        File.WriteAllText(Path.Combine(root,"note.md"),"Session note\n");
        Result(Mirror,2,"""{"conclusion":{"verdict":"old"}}""");
        Result(Mirror,10,"""{"conclusion":{"verdict":"approve"}}""");
        Directory.CreateDirectory(Path.Combine(root,"flights",Mirror,"attempt-20","result.json"));
    }

    private void Result(string flight, int index, string value)
    {
        string path=Directory.CreateDirectory(Path.Combine(root,"flights",flight,$"attempt-{index}")).FullName;
        File.WriteAllText(Path.Combine(path,"result.json"),value);
    }

    private (int Exit,string Output,string Error) Run()
    {
        string? installed=Environment.GetEnvironmentVariable("SCRIBE_STAGE_B_TEST_COMMAND");
        var info=new ProcessStartInfo(installed ?? "dotnet")
        {
            WorkingDirectory=root,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true
        };
        if (installed is null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        foreach (string arg in new[] {"prepare-stage-b","q","quality",Mirror}) info.ArgumentList.Add(arg);
        foreach (string key in new[] {"OP_PROVENANCE_MD","OP_NAME_PREFIX","OP_LOCK_ROUNDS","OP_POLL_SECONDS"}) info.Environment.Remove(key);
        info.Environment["OP_SCRATCH"]=Path.Combine(root,"scratch");
        info.Environment["SSHX_HOME"]=Path.Combine(root,"flights");
        info.Environment["ORCH_NOTE"]=Path.Combine(root,"note.md");
        info.Environment["REGEN"]="0";
        info.Environment["JF_FLIGHT"]=Judge;
        using var child=Process.Start(info)!;
        Task<string> stdout=child.StandardOutput.ReadToEndAsync(),stderr=child.StandardError.ReadToEndAsync();
        child.WaitForExit();return (child.ExitCode,stdout.GetAwaiter().GetResult(),stderr.GetAwaiter().GetResult());
    }

    [Fact]
    public void ReadsTheLatestNumericAttemptAndAppliesOrderedSessionOverrides()
    {
        Result(Judge,1,"""{"conclusion":{"verdict":"revise","blocking_findings":[{"claim":"β"}]}}""");
        var result=Run();
        Assert.Equal(0,result.Exit);Assert.Equal("",result.Error);
        Assert.Contains("verdict approve blocking 0 advisory 0",result.Output);
        string body=File.ReadAllText(Filled);
        string[] markers=["Session block","The actual target.","Session note","## Judgement-form fixes","1. {\"claim\": \"β\"}","## Pre-freeze review identity"];
        int previous=-1;
        foreach (string marker in markers)
        {
            int found=body.IndexOf(marker,StringComparison.Ordinal);
            Assert.True(found>previous,marker);previous=found;
        }
        Assert.Equal(result,Run());Assert.Equal(body,File.ReadAllText(Filled));
    }

    [Fact]
    public void MissingJudgementRetainsTheFilledBriefUpToTheFailedRead()
    {
        var result=Run();
        Assert.Equal(11,result.Exit);Assert.StartsWith("PIPELINE_INPUT_MISSING judgement result",result.Error);
        string partial=File.ReadAllText(Filled);
        Assert.Contains("Session note",partial);
        Assert.DoesNotContain("## Pre-freeze review identity",partial);
    }

    public void Dispose() => Directory.Delete(root,recursive:true);
}
