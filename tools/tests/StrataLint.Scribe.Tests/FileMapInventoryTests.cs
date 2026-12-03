using System.Diagnostics;
using System.Text.Json;

namespace StrataLint.Scribe.Tests;

public sealed class FileMapInventoryTests
{
    [Fact]
    public void ReportsTheCompiledTypesForTheTwoScribeFileMapRoles()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();

        var exit = ScribeCli.Run(["filemap", "--actor-bindings"], Path.GetTempPath(), output, errors);

        Assert.Equal(0, exit);
        Assert.Equal("", errors.ToString());
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(2, result.RootElement.EnumerateObject().Count());
        Assert.Equal("StrataLint.Scribe.ScribeEmitter", result.RootElement.GetProperty("ScribeEmitter").GetString());
        Assert.Equal("StrataLint.Scribe.ScribeScriptHost", result.RootElement.GetProperty("ScribeCompiler").GetString());
    }

    [Fact]
    public void ReportsOnlyTheCompiledReleaseCommandType()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();

        var exit = ScribeCli.Run(["filemap", "--release-actor-binding"], Path.GetTempPath(), output, errors);

        Assert.True(exit == 0, errors.ToString());
        Assert.Empty(errors.ToString());
        using var result = JsonDocument.Parse(output.ToString());
        var binding = Assert.Single(result.RootElement.EnumerateObject());
        Assert.Equal("ScribeReleaseCommands", binding.Name);
        Assert.Equal("StrataLint.Scribe.ScribeReleaseCommands", binding.Value.GetString());
    }

    [Fact]
    public void ReportsTheCompiledSdkAdmissionAndBatchTypes()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();

        var exit = ScribeCli.Run(["filemap", "--sdk-actor-binding"], Path.GetTempPath(), output, errors);

        Assert.True(exit == 0, errors.ToString());
        Assert.Empty(errors.ToString());
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(2, result.RootElement.EnumerateObject().Count());
        Assert.Equal("StrataLint.Scribe.ScribeSdkAdmission", result.RootElement.GetProperty("ScribeSdkAdmission").GetString());
        Assert.Equal("StrataLint.Scribe.ScribeSdkBatch", result.RootElement.GetProperty("ScribeSdkBatch").GetString());
    }

    [Fact]
    public void ReportsTheRunningReportProducerAndBothRegistrationReaders()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(0, ScribeCli.Run(["filemap", "--report-producer-binding"], Path.GetTempPath(), output, errors));
        Assert.Empty(errors.ToString());
        using var result = JsonDocument.Parse(output.ToString());
        var bindings = result.RootElement;
        Assert.Equal(3, bindings.EnumerateObject().Count());
        Assert.Equal("StrataLint.Scribe.StatementProjectionReconciliation", bindings.GetProperty("StatementProjectionReconciliation").GetString());
        Assert.Equal("StrataLint.Engine.ReportProducerScope", bindings.GetProperty("ReportProducerScope").GetString());
        Assert.Equal("StrataLint.Scribe.PublishedScribeInputs", bindings.GetProperty("PublishedScribeInputs").GetString());
    }

    [Theory]
    [InlineData("--release-actor-binding", "filemap")]
    [InlineData("filemap", "--release-actor-binding", "extra")]
    [InlineData("filemap", "--release-actor-binding", "--release-actor-binding")]
    [InlineData("filemap", "--release-actor-binding", "--actor-bindings")]
    [InlineData("filemap", "--actor-bindings", "--release-actor-binding")]
    [InlineData("filemap", "--check", "--release-actor-binding")]
    [InlineData("filemap", "--sdk-actor-binding", "--check")]
    [InlineData("filemap", "--actor-bindings", "--sdk-actor-binding")]
    [InlineData("filemap", "--report-producer-binding", "--check")]
    public void RejectsInvalidActorQueryArguments(params string[] arguments)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();

        var exit = ScribeCli.Run(arguments, Path.GetTempPath(), output, errors);

        Assert.Equal(2, exit);
        Assert.Empty(output.ToString());
        Assert.StartsWith("usage:", errors.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ListsRegisteredDocumentsFromTheWorkingTreeWithoutInstallingTheToolsArchive()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            void Write(string path, string bytes)
            {
                var file = Path.Combine(root.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, bytes);
            }
            Git(root.FullName, "init", "--quiet");
            Write("global.json", "{}");
            Write(".gitignore", "Blueprint/Ignored.scribe.cs\n");
            Write("Meta/tools-release.json", """{"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""");
            Write("Meta/FILEMAP.toml", Manifest);
            foreach (var name in new[] { "Tracked", "Missing", "New", "Helper", "Ignored" })
                Write("Blueprint/" + name + ".scribe.cs", "");
            Git(root.FullName, "add", "Blueprint/Tracked.scribe.cs", "Blueprint/Missing.scribe.cs");
            File.Delete(Path.Combine(root.FullName, "Blueprint/Missing.scribe.cs"));

            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = ScribeCli.Run(["filemap", "--generated-artifacts"], root.FullName, output, error);
            Assert.True(exit == 0, error.ToString());
            using var result = JsonDocument.Parse(output.ToString());
            var rows = result.RootElement.EnumerateArray().Select(item => (
                item.GetProperty("path").GetString(), item.GetProperty("producer").GetString(),
                item.GetProperty("artifact_id").GetString())).ToArray();
            Assert.Equal([
                ("Blueprint/New.md", "ScribeEmitter", "none"),
                ("Blueprint/Tracked.md", "ScribeEmitter", "none"),
                ("Generated/FILEMAP.md", "FileMapEmitter", "A-FILEMAP"),
                ("tools/Generated/scribe-emissions.v1.json", "ScribeEmitter", "A-SCRIBE"),
            ], rows);
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "Generated")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void UsesTheNestedGitCheckoutWhenProjectMarkersAreMissing(bool hasSdk, bool hasBlueprint)
    {
        var outer = Directory.CreateTempSubdirectory();
        try
        {
            Git(outer.FullName, "init", "--quiet");
            File.WriteAllText(Path.Combine(outer.FullName, "global.json"), "{}");
            File.WriteAllText(Path.Combine(outer.CreateSubdirectory("Meta").FullName, "FILEMAP.toml"), Manifest);
            File.WriteAllText(Path.Combine(outer.CreateSubdirectory("Blueprint").FullName, "Outer.scribe.cs"), "");

            var inner = outer.CreateSubdirectory("candidate");
            Git(inner.FullName, "init", "--quiet");
            var meta = inner.CreateSubdirectory("Meta");
            File.WriteAllText(Path.Combine(meta.FullName, "FILEMAP.toml"), Manifest);
            if (hasSdk) File.WriteAllText(Path.Combine(inner.FullName, "global.json"), "{}");
            if (hasBlueprint)
                File.WriteAllText(Path.Combine(inner.CreateSubdirectory("Blueprint").FullName, "Inner.scribe.cs"), "");

            using var output = new StringWriter();
            using var error = new StringWriter();
            var exit = ScribeCli.Run(["filemap", "--generated-artifacts"], meta.FullName, output, error);
            Assert.True(exit == 0, error.ToString());
            using var result = JsonDocument.Parse(output.ToString());
            var paths = result.RootElement.EnumerateArray().Select(item => item.GetProperty("path").GetString());
            string[] fixedPaths = ["Generated/FILEMAP.md", "tools/Generated/scribe-emissions.v1.json"];
            Assert.Equal(hasBlueprint ? ["Blueprint/Inner.md", .. fixedPaths] : fixedPaths, paths);
        }
        finally
        {
            outer.Delete(recursive: true);
        }
    }

    private static void Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }

    private const string Manifest = """
        schema_version = 6
        files = [
          { pattern = "Blueprint/*.scribe.cs", exclude = ["Blueprint/Helper.scribe.cs"], kind = "data", admission_plane = "content", produced_by = "none", consumed_by = ["ScribeEmitter"], verified_by = ["ScribeCompiler"], artifact_id = "none", runtime_disposition = "committed-source" },
        ]
        [residence_policy]
        case_id = "RESIDENCE-EPOCH"
        desired = "data-must-live-outside-tools"
        known_violation_count = 0
        status = "closed"
        [evidence.artifact_kinds."md"]
        profile = "opaque-text"
        selectors = ["result"]
        path_selectors = ["formal"]
        """ + "\n";
}
