using System.Text;
using System.Text.Json;

namespace StrataLint.Scribe.Tests;

public sealed class ProjectionSnapshotCommandTests
{
    private const string Project = "tools/Example/Example.csproj";
    private const string Pointer = "Meta/ReportProducers/scribe-content.json";
    private static Dictionary<string, byte[]?> Files() => new()
    {
        [Project] = null,
        ["inputs/live.txt"] = null,
        [Pointer] = Encoding.UTF8.GetBytes("""{"schema":"report-producer-scope-v2","registration":"lean-report-inputs.json","scope":"scribe-content","projects":["tools/Example/Example.csproj"]}"""),
        ["lean-report-inputs.json"] = Encoding.UTF8.GetBytes("""{"producer_scopes":{"lean-report":{"include":[],"exclude":[]},"scribe-content":{"include":[{"pattern":"inputs/*.txt","optional":false}],"exclude":[]}},"inspector_sources":{"include":[],"exclude":[]}}"""),
        ["Meta/engineering-projects.json"] = Encoding.UTF8.GetBytes("""{"version":1,"projects":[{"path":"tools/Example/Example.csproj","assembly":"Example","role":"production","include":[],"exclude":[],"references":[],"owner":null,"owned_test_assembly":"Example.Tests","test_partition":null,"root_namespace":"Example","namespace_exclude":[],"global_namespace_exceptions":[]}],"historical_projects":[],"rule_build_inputs":[]}"""),
    };

    private static (int Code, string Output, string Error) Run(string json)
    {
        using var input = new StringReader(json);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = ScribeCli.Run(["lean-inputs", "--projection-affected", "--snapshot-from", "-"],
            "unmaterialized-snapshot", output, error, input);
        return (code, output.ToString().TrimEnd(), error.ToString().TrimEnd());
    }

    [Theory]
    [InlineData("inputs/deleted.txt", "true")]
    [InlineData("tools/Example/Example.csproj", "true")]
    [InlineData("notes.md", "false")]
    public void UsesTheSuppliedSnapshotAndChangedPaths(string change, string expected)
    {
        var result = Run(JsonSerializer.Serialize(new { files = Files(), changes = new[] { change } }));
        Assert.Equal((0, expected, ""), result);
    }

    [Theory]
    [InlineData(false, "references absent input")]
    [InlineData(true, "Missing projection snapshot contents")]
    public void PreservesRegistrationRefusalsForAnEmptyChange(bool omitBody, string diagnostic)
    {
        var files = Files();
        if (omitBody) files[Pointer] = null;
        else files.Remove(Project);
        var result = Run(JsonSerializer.Serialize(new { files, changes = Array.Empty<string>() }));
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Output);
        Assert.Contains(diagnostic, result.Error);
    }

    [Fact]
    public void RejectsAnAmbiguousInventory()
    {
        var result = Run("""{"files":{"a.txt":null,"a.txt":null},"changes":[]}""");
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Output);
        Assert.Contains("Invalid projection snapshot", result.Error);
    }

    [Theory]
    [InlineData("""{"files":{}}""", "requires the report inputs")]
    [InlineData("""{"files":{},"files":{}}""", "Invalid dependency snapshot")]
    [InlineData("""{"files":{"lean-report-inputs.json":"!"}}""", "Invalid dependency snapshot")]
    public void DependencySnapshotRejectsInvalidRequestsBeforeReadingAnyRuntime(string json, string diagnostic)
    {
        using var input = new StringReader(json);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = ScribeCli.Run(["content-check", "--dependency-sources", "--snapshot-from", "-"],
            "unmaterialized-snapshot", output, error, input);
        Assert.Equal(2, code);
        Assert.Empty(output.ToString());
        Assert.Contains(diagnostic, error.ToString());
    }
}
