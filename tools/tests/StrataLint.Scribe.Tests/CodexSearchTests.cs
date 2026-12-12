using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace StrataLint.Scribe.Tests;

public sealed class CodexSearchTests
{
    private const string Carrier = "You are one independent search seat (nyxid-oracle, ChatGPT Pro).";
    private const string ReadRemote = "Read single files at a remote URL.";
    private const string ReadDeep = "Read this repository first.";
    private const string Renderer = "trureturing-search-brief";
    private const string Previous = "pre-existing output 🦉\n";
    private const string Worktree = "worktree with spaces/数";
    private const string Results = "output with spaces/🔍";
    private const string Introduction =
        $"You are one independent search seat (codex-cli, thinking stage, read-only). Write nothing outside `{Results}`; make no commits, pushes or GitHub writes.";
    private const string Reading =
        $"Your worktree `{Worktree}` is a detached checkout of `origin/dev`. Read the repository locally, use web search and arXiv for the literature, "
        + "and run `ls Problems/`, `gh issue list --state all --search \"Preregister in:title\" --limit 500` and "
        + "`gh issue list --state all --search \"preregistration in:title\" --limit 500` yourself for the exclusion checks.";

    [Fact]
    public void DeepUsesSessionInputsAndTheEmbeddedBlock()
    {
        using var session = new Session();
        File.WriteAllText(Path.Combine(session.Root, "exclusions"), "déjà vu 🦉\r\nsecond\r\n\r\n");
        var result = session.Run(session.Carrier("deep"), "A", "007");
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        var arguments = session.RendererArguments();
        Assert.Equal("codex-cli:doc-codex-search-A-r007", arguments[0]);
        Assert.Equal(session.Briefs, Path.GetDirectoryName(arguments[1]));
        Assert.NotEqual(session.File("007"), arguments[1]);
        Assert.Equal("deep", arguments[2]);
        Assert.Equal(3, arguments.Length);

        var text = AssertSuccess(session.File("007"), result.Output);
        Assert.StartsWith(Introduction + " Seat fixture.\n\n" + Reading
            + " Also skip these candidates, which this session has already assessed (deferred, yielded to another active driver, or famous-hard): "
            + "déjà vu 🦉\nsecond\n\n" + ReadDeep + "\nFinish 🚀.\n\n## MathDB access", text, StringComparison.Ordinal);
        Assert.EndsWith("Report the page ids and solution counts you read.\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void QuickUsesWindowAndScratchOverrideWithoutReadingExclusions()
    {
        using var session = new Session();
        File.WriteAllBytes(Path.Combine(session.Root, "exclusions"), [0xff]);
        File.WriteAllText(Path.Combine(session.Briefs, "mathdb-access-block.md"), "\r\nOverride 🐙\r\n");

        var result = session.Run(session.Carrier("quick"), "A", "007", "quick", "2611-2612");

        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Error);
        var arguments = session.RendererArguments();
        Assert.Equal("codex-cli:doc-codex-search-A-r007", arguments[0]);
        Assert.Equal(new[] { "quick", "2611-2612" }, arguments[2..]);
        Assert.Equal(Introduction + " Seat fixture.\n\n" + Reading + "\n\nFinish 🚀.\n\nOverride 🐙\n",
            AssertSuccess(session.File("007"), result.Output));
    }

    [Theory]
    [InlineData("deep")]
    [InlineData("quick")]
    public void RetainsReadingPhrasesThatAppearInIssueTitles(string track)
    {
        using var session = new Session();
        File.WriteAllText(Path.Combine(session.Root, "exclusions"), "Previous session notes.");
        const string listing = "#101 Preregister: Read single files at a pin. Read this repository first.";
        var result = session.Run(session.Carrier(track) + listing, "A", "1", track);
        Assert.Equal(0, result.Exit);
        Assert.Contains(listing, System.IO.File.ReadAllText(session.File()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("carrier-missing", "search carrier anchor missing or ambiguous")]
    [InlineData("carrier-duplicate", "search carrier anchor missing or ambiguous")]
    [InlineData("reading-missing", "search repository anchor missing or ambiguous")]
    [InlineData("reading-end-missing", "search repository anchor missing or ambiguous")]
    public void InvalidTemplateKeepsExistingBrief(string scenario, string diagnostic)
    {
        using var session = new Session();
        var text = session.Carrier("quick");
        text = scenario switch
        {
            "carrier-missing" => text.Replace(Carrier, "", StringComparison.Ordinal),
            "carrier-duplicate" => text + Carrier,
            "reading-missing" => text.Replace(ReadRemote, "", StringComparison.Ordinal),
            "reading-end-missing" => Carrier + "\n\n" + ReadRemote,
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        File.WriteAllText(session.File(), Previous);

        var result = session.Run(text, "A", "1", "quick");

        Assert.Equal((13, "", "BRIEF_ERROR " + diagnostic + "\n"), result);
        session.AssertOnlyPreviousBrief();
    }

    [Fact]
    public void RendererFailureDrainsBothStreamsAndSupportsRetry()
    {
        using var session = new Session();
        File.WriteAllText(session.File(), Previous);
        File.WriteAllText(Path.Combine(session.Root, "fixture-exit"), "withdrawn query\n");

        var failed = session.Run(session.Carrier("quick"), "A", "1", "quick");

        Assert.Equal((16, "", $"withdrawn query\nBRIEF_IO_ERROR {Renderer} exited with status 7\n"), failed);
        session.AssertOnlyPreviousBrief();

        File.Delete(Path.Combine(session.Root, "fixture-exit"));
        var restored = session.Run(session.Carrier("quick"), "A", "1", "quick");

        Assert.Equal(0, restored.Exit);
        Assert.Empty(restored.Error);
        Assert.Contains("Finish 🚀.", AssertSuccess(session.File(), restored.Output), StringComparison.Ordinal);
        Assert.Equal(new[] { session.File() }, Directory.GetFiles(session.Briefs));
    }

    [Theory]
    [InlineData("A", "0", "quick", "doc-", 13, "positive round required")]
    [InlineData("../A", "1", "quick", "doc-", 13, "invalid name: ../A")]
    [InlineData("A", "1", "quick", "../", 13, "invalid name: ../")]
    [InlineData("A", "1", "other", "doc-", 13, "track must be deep or quick")]
    [InlineData("A", "1", "deep", "doc-", 11, "missing input: exclusions")]
    public void InvalidRequestStopsBeforeStartingRenderer(
        string letter, string round, string track, string prefix, int status, string diagnostic)
    {
        using var session = new Session { Prefix = prefix };
        File.WriteAllText(session.File(), Previous);

        var result = session.Run(session.Carrier("quick"), letter, round, track);

        Assert.Equal((status, "", "BRIEF_ERROR " + diagnostic + "\n"), result);
        Assert.False(File.Exists(Path.Combine(session.Root, "renderer-arguments")));
        session.AssertOnlyPreviousBrief();
    }

    [Fact]
    public void MissingRendererDoesNotUseTheCurrentDirectory()
    {
        using var session = new Session();
        File.Move(session.RendererPath, Path.Combine(session.Root, Renderer));

        var result = session.Run(session.Carrier("quick"), "A", "1", "quick");

        Assert.Equal((12, "", $"BRIEF_ERROR missing tool: {Renderer}\n"), result);
    }

    [Fact]
    public void ExistingOutputRetainsUnixPermissionsAndRefusesReadOnlyWrites()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var session = new Session();
        var path = session.File();
        File.WriteAllText(path, Previous);
        var readOnly = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(path, readOnly);
        try
        {
            Assert.Equal(16, session.Run(session.Carrier("quick"), "A", "1", "quick").Exit);
            Assert.Equal(Previous, File.ReadAllText(path));
            Assert.Equal(readOnly, File.GetUnixFileMode(path));
        }
        finally
        {
            File.SetUnixFileMode(path, readOnly | UnixFileMode.UserWrite);
        }
        Assert.Equal(0, session.Run(session.Carrier("quick"), "A", "1", "quick").Exit);
        Assert.Equal(readOnly | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void ExclusionsResolveSymlinkBeforeParentDirectory()
    {
        using var session = new Session { Exclusions = "redirect/../notes.md" };
        var real = Path.Combine(session.Root, "real");
        var child = Directory.CreateDirectory(Path.Combine(real, "subdir"));
        Directory.CreateSymbolicLink(Path.Combine(session.Root, "redirect"), child.FullName);
        File.WriteAllText(Path.Combine(real, "notes.md"), "Outside the linked subdirectory.");
        var result = session.Run(session.Carrier("deep"), "A", "1", "deep");
        Assert.Equal(0, result.Exit);
        Assert.Contains("Outside the linked subdirectory.", File.ReadAllText(session.File()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gh")]
    [InlineData("git")]
    public void MissingQueryToolPreservesPreviousBrief(string tool)
    {
        using var session = new Session();
        File.WriteAllText(session.File(), Previous);
        File.Delete(Path.Combine(session.Root, "bin", tool));
        var result = session.Run(session.Carrier("quick"), "A", "1", "quick");
        Assert.Equal((12, "", $"BRIEF_ERROR missing tool: {tool}\n"), result);
        session.AssertOnlyPreviousBrief();
    }

    private static string AssertSuccess(string path, string output)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Equal(FormattableString.Invariant($"{path} {text.EnumerateRunes().Count()}\n"), output);
        return text;
    }

    [Fact]
    public void PositionalQuickKeepsScalarIdentifiersAndKernelPathResolution()
    {
        using var session = new Session();
        session.ConfigurePositionalTools();
        var resolved = Directory.CreateDirectory(Path.Combine(session.Root, "actual", "child"));
        Directory.CreateSymbolicLink(Path.Combine(session.Root, "linked"), resolved.FullName);
        var run = session.RunPositional("nyxid-oracle:example", "linked/../brief.md", "quick", "2611-2612");
        var path = Path.Combine(session.Root, "actual", "brief.md");
        Assert.Equal(0, run.Exit);
        Assert.Empty(run.Error);
        Assert.Equal($"RENDERED track=quick out=linked/../brief.md sha=abcdef bytes={new FileInfo(path).Length}\n", run.Output);
        var markdown = File.ReadAllText(path);
        Assert.Contains("November 2026 to December 2026", markdown, StringComparison.Ordinal);
        Assert.EndsWith("#1 10.1234/\uE000, 10.1234/🦉, A123457, 𝟐𝟓𝟏𝟐.𝟏𝟐𝟑𝟒\n", markdown, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(session.Root, "brief.md")));
    }

    [Fact]
    public void PositionalRefusalsPreserveEarlierOutputAndDiagnostics()
    {
        using var session = new Session();
        session.ConfigurePositionalTools();
        File.WriteAllText(Path.Combine(session.Root, "brief.md"), Previous);
        var directory = session.RunPositional("A", "brief.md/nested", "deep");
        Assert.Equal((1, "", "trureturing-search-brief: brief.md/nested: Not a directory (os error 20)\n"), directory);
        var invalid = session.RunPositional("A", "brief.md", "bad");
        Assert.Equal((13, "", "trureturing-search-brief: TRACK must be deep or quick, got 'bad'\n"), invalid);
        File.Delete(Path.Combine(session.Root, "bin", "gh"));
        var missing = session.RunPositional("A", "brief.md", "deep");
        Assert.Equal((12, "", "trureturing-search-brief: gh: No such file or directory (os error 2)\n"), missing);
        Assert.Equal(Previous, File.ReadAllText(Path.Combine(session.Root, "brief.md")));
    }

    // The test assembly's executable serves as the positional renderer fixture.
    public static int Main(string[] args)
    {
        File.WriteAllText("renderer-arguments", JsonSerializer.Serialize(args));
        File.Copy("fixture-markdown", args[1], overwrite: true);
        Console.Out.Write(new string('x', 128 * 1024));
        if (!File.Exists("fixture-exit"))
            return 0;
        Console.Error.Write(File.ReadAllText("fixture-exit"));
        return 7;
    }

    private sealed class Session : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("scribe-search.");
        private readonly string dotnetRoot = Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory());
        public string Root { get; }
        public string Briefs { get; }
        public string RendererPath { get; }
        public string Prefix { get; init; } = "doc-";
        public string Exclusions { get; init; } = "exclusions";

        public Session()
        {
            Root = directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
            // macOS TMPDIR can have symlink ancestors.
            if (OperatingSystem.IsMacOS() && Root.StartsWith("/var/", StringComparison.Ordinal))
                Root = "/private" + Root;
            Briefs = Directory.CreateDirectory(Path.Combine(Root, "session dir", "briefs")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(Root, "scratch"), Path.GetDirectoryName(Briefs)!);
            var bin = Directory.CreateDirectory(Path.Combine(Root, "bin"));
            RendererPath = Path.Combine(bin.FullName, Renderer);
            WriteTool(Renderer, "exec \"$DOTNET_ROOT/dotnet\" \"$SCRIBE_SEARCH_FIXTURE\" \"$@\"");
            System.IO.File.CreateSymbolicLink(Path.Combine(bin.FullName, "gh"), RendererPath);
            System.IO.File.CreateSymbolicLink(Path.Combine(bin.FullName, "git"), RendererPath);
        }

        public string File(string round = "1") => Path.Combine(Briefs, $"codex-search-A-r{round}.md");

        public string Carrier(string track) => CodexSearchTests.Carrier + " Seat fixture.\r\n\r\n"
            + ReadRemote + "\r\n\r\n" + (track == "deep" ? ReadDeep + "\r\n" : "") + "Finish 🚀.\r\n";

        public string[] RendererArguments() =>
            JsonSerializer.Deserialize<string[]>(System.IO.File.ReadAllText(Path.Combine(Root, "renderer-arguments")))!;

        public (int Exit, string Output, string Error) Run(string carrier, params string[] args)
        {
            System.IO.File.WriteAllText(Path.Combine(Root, "fixture-markdown"), carrier);
            return RunCommand("SCRIBE_SEARCH_TEST_COMMAND", "codex-search", args);
        }

        private void WriteTool(string name, string body)
        {
            if (OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("The search archives run on Linux and macOS.");
            var path = Path.Combine(Root, "bin", name);
            System.IO.File.Delete(path);
            System.IO.File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
            System.IO.File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public void ConfigurePositionalTools()
        {
            WriteTool("git", "case \"$1\" in fetch) exit 0;; rev-parse) echo abcdef;; *) exit 70;; esac");
            WriteTool("gh", "echo '#1 𝑥A123456 A123457 𝟐𝟓𝟏𝟐.𝟏𝟐𝟑𝟒 10.1234/🦉. 10.1234/\uE000'");
        }

        public (int Exit, string Output, string Error) RunPositional(params string[] args) =>
            RunCommand("SCRIBE_POSITIONAL_TEST_COMMAND", "search-brief", args);

        private (int Exit, string Output, string Error) RunCommand(string variable, string subcommand, string[] args)
        {
            var command = Environment.GetEnvironmentVariable(variable);
            var start = new ProcessStartInfo(command ?? Path.Combine(dotnetRoot, "dotnet"))
            {
                WorkingDirectory = Root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (command is null)
                start.ArgumentList.Add(typeof(ScribeCli).Assembly.Location);
            if (command is null || subcommand == "codex-search")
                start.ArgumentList.Add(subcommand);
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            start.Environment["DOTNET_ROOT"] = dotnetRoot;
            start.Environment["SCRIBE_SEARCH_FIXTURE"] = typeof(CodexSearchTests).Assembly.Location;
            start.Environment["PATH"] = Path.GetDirectoryName(RendererPath);
            start.Environment["OP_SCRATCH"] = "scratch";
            start.Environment["OP_NAME_PREFIX"] = Prefix;
            start.Environment["OP_SEARCH_WORKTREE"] = Worktree;
            start.Environment["OP_SEARCH_OUTPUT_DIR"] = Results;
            start.Environment["OP_CODEX_EXCLUSIONS"] = Exclusions;
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            child.WaitForExit();
            return (child.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }

        public void AssertOnlyPreviousBrief()
        {
            Assert.Equal(new[] { File() }, Directory.GetFiles(Briefs));
            Assert.Equal(Previous, System.IO.File.ReadAllText(File()));
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
