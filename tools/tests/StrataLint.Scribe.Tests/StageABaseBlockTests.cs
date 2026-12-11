using System.Diagnostics;
using System.Security.Cryptography;

namespace StrataLint.Scribe.Tests;

public sealed class StageABaseBlockTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("scribe-stage-a-").FullName;

    private (int Exit, string Output, string Error) Run(params string[] arguments)
    {
        string? installed = Environment.GetEnvironmentVariable("SCRIBE_STAGE_A_TEST_COMMAND");
        var info = new ProcessStartInfo(installed ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory,
        };
        if (installed is null) info.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
        info.ArgumentList.Add("add-base-blocks");
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        info.Environment["OP_SCRATCH"] = directory;
        info.Environment.Remove("OP_NAME_PREFIX");
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    [Fact]
    public void DefaultSectionsMatchTheHistoricalBytesAndAreIdempotent()
    {
        string path = Path.Combine(directory, "brief.md");
        File.WriteAllText(path, "Title\n## Steps\nExisting\n");
        Assert.Equal((0, "brief.md blocks added: 3\nbrief.md blocks added: 0\n", ""), Run("brief.md", "brief.md"));
        Assert.Equal("f07079922866f49812e900963fc0b56d2d1f96e482da8b85a86d46c918752d9c",
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
    }

    [Fact]
    public void ExplicitBasePreservesOtherTextAndAlreadyProcessedFiles()
    {
        string[] sections = ["**Public surface is deliberate.** first\n\n",
            "**Imports are minimal and each is consumed.** second\n\n", "**Provenance is typed third\n\n"];
        File.WriteAllText(Path.Combine(directory, "source"), string.Concat(sections));
        string first = Path.Combine(directory, "first");
        File.WriteAllText(first, "## Steps\r\n" + sections[0]);
        var call = Run("--base", "source", "first", "missing");
        Assert.Equal(11, call.Exit);
        Assert.Equal("first blocks added: 2\n", call.Output);
        Assert.StartsWith("BRIEF_INPUT_MISSING", call.Error);
        Assert.Equal("## Steps\n\n" + sections[2] + "\n" + sections[1] + sections[0], File.ReadAllText(first));
    }

    [Fact]
    public void RejectsMissingSectionsAndMalformedBriefsBeforeWriting()
    {
        string path = Path.Combine(directory, "brief");
        File.WriteAllText(path, "no heading");
        var malformed = Run("brief");
        Assert.Equal((13, "", "BRIEF_INVALID_INPUT AssertionError: brief\n"), malformed);
        Assert.Equal("no heading", File.ReadAllText(path));
        Assert.Equal(13, Run("--base", "brief", "brief").Exit);
        Assert.Equal(10, Run("--base", "brief").Exit);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
