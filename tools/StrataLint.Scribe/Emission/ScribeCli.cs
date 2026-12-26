using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe;

public static class ScribeCli
{
    public static ImmutableArray<string> ImplementedCommands { get; } =
    [
        "add-base-blocks",
        "codex-search",
        "search-brief",
        "lane-brief",
        "split-stage-brief",
        "fix-brief-door-base",
        "prepare-stage-briefs",
        "fill-mirror-fixes",
        "prepare-stage-b",
        "review-briefs",
        "apply-review-revisions",
        "prepare-review-round",
        "prepare-codex-reviews",
        "rework-brief",
        "continuation-head",
        "rehead",
        "stage-b-head",
        "lock-retry-head",
        "mirror-fix-continuation",
        "compact-search-exclusions",
        "lane-from-probe",
        "append-standing",
        "standing-body",
        "seat-recovery-brief",
        "search-sections",
        "seat-dispatch-brief",
        "final-ci-body",
        "content-check",
        "emit",
        "emit-selected",
        "filemap",
        "lean-inputs",
        "resources",
        "resources release",
        "resources verify-release",
        "scripts",
    ];

    public static int Run(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TextWriter output,
        TextWriter error) => Run(arguments, workingDirectory, output, error, input: null);

    internal static int Run(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TextWriter output,
        TextWriter error,
        TextReader? input,
        Func<ProcessStartInfo, SelectedEmission.Child>? startChild = null,
        Action<DirectoryInfo>? deleteScratch = null,
        CancellationToken captureCancellation = default,
        ScopedReportInput.Decide? reportInput = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var command = arguments.Count == 0 ? string.Empty : arguments[0];
        if (command == "seat-recovery-brief")
            return SeatRecoveryBrief.Run(arguments, error);
        if (command == "search-sections")
            return SearchSections.Run(arguments, error);
        if (command == "seat-dispatch-brief")
            return SeatDispatchBrief.Run(arguments, error);
        if (arguments is ["final-ci-body"])
            return FinalCiBody.Run(input ?? Console.In, output, error);
        if (command is "standing-body" or "append-standing")
            return StandingBody.Run(arguments, workingDirectory, output, error, input ?? Console.In);
        if (command == "lane-from-probe")
            return ProbeLane.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "compact-search-exclusions")
            return SearchExclusions.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "mirror-fix-continuation")
            return MirrorContinuation.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "lock-retry-head")
            return LockRetryHead.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "stage-b-head")
            return StageBHead.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "rehead")
            return Rehead.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "continuation-head")
            return ContinuationHead.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "rework-brief")
            return ReworkBrief.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "prepare-codex-reviews")
            return CodexReviewRound.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "prepare-review-round")
            return ReviewPreparation.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "apply-review-revisions")
            return ReviewRevisions.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "review-briefs")
            return ReviewBriefs.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "prepare-stage-b")
            return StageBPreparation.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "fill-mirror-fixes")
            return MirrorFindings.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "prepare-stage-briefs")
            return StagedPreparation.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "fix-brief-door-base")
            return BriefDoorBase.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "split-stage-brief")
            return StageBriefSplit.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "lane-brief")
            return LaneBrief.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "add-base-blocks")
            return StageABaseBlocks.Run(arguments.Skip(1).ToArray(), workingDirectory, output, error);
        if (command == "search-brief")
            return PositionalSearchCommand.Run(arguments, workingDirectory, output, error);
        if (command == "codex-search")
            return CodexSearchCommand.Run(arguments, workingDirectory, output, error);

        try
        {
            if (arguments is ["filemap", "--actor-bindings"])
            {
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    ScribeEmitter = typeof(ScribeEmitter).FullName,
                    ScribeCompiler = typeof(ScribeScriptHost).FullName,
                }));
                return 0;
            }
            if (arguments is ["filemap", "--generated-artifacts"])
                return FileMapEmitter.WriteGeneratedArtifacts(GitRepositorySnapshotReader.WorktreeRoot(workingDirectory), output);
            if (arguments is ["emit-selected"])
                return SelectedEmission.Run(FindRepositoryRoot(workingDirectory), error,
                    startChild: startChild, deleteScratch: deleteScratch, captureCancellation: captureCancellation);
            if (arguments is ["lean-inputs", "--affected", "--paths-from", var manifest, "--base", var revision])
                return PullRequestLeanChecks.Plan(FindRepositoryRoot(workingDirectory), ReadPaths(manifest, input), output, revision);
            if (arguments is ["lean-inputs", "--affected", "--paths-from", var changed])
                return PullRequestLeanChecks.Plan(FindRepositoryRoot(workingDirectory), ReadPaths(changed, input), output);
            if (arguments is ["content-check", "--scoped", "--report", var artifact, "--targets-from", var targets,
                "--paths-from", var changedPaths] && !string.IsNullOrWhiteSpace(artifact)
                && !string.IsNullOrWhiteSpace(targets) && !string.IsNullOrWhiteSpace(changedPaths))
                return PullRequestLeanChecks.Check(FindRepositoryRoot(workingDirectory), artifact,
                    ReadPaths(targets, input), ReadPaths(changedPaths, input), output, error, reportInput);
            if (arguments is ["content-check", "--scoped", "--targets-from", var emptyTargets,
                "--paths-from", var paths] && !string.IsNullOrWhiteSpace(emptyTargets) && !string.IsNullOrWhiteSpace(paths))
                return PullRequestLeanChecks.Check(FindRepositoryRoot(workingDirectory), null,
                    ReadPaths(emptyTargets, input), ReadPaths(paths, input), output, error, reportInput);
        }
        catch (SelectedEmission.UnsettledChildException exception)
        {
            // Program.Main calls this boundary. Keep the live owner and input
            // here, rather than unwinding into process exit or claiming stderr
            // transfers a Process/Task. These joins deliberately have no timeout:
            // the capture/recovery deadlines do not end caller responsibility.
            var failures = new List<Exception> { exception.InnerException! };
            try
            {
                error.WriteLine($"scribe: CLI retains recovery ownership: {exception.Child.Identity}; input retained: {exception.ProtectedInput}; waiting for native exit and pending output read");
            }
            catch (Exception diagnostic) { failures.Add(diagnostic); }
            exception.Child.Exited.GetAwaiter().GetResult();
            if (exception.PendingRead is { } read)
            {
                try { read.GetAwaiter().GetResult(); }
                catch (Exception readFailure) { failures.Add(readFailure); }
            }
            try { exception.Child.Release(); }
            catch (Exception release) { failures.Add(release); }
            if (exception.RetainedDirectory is { } directory)
            {
                try
                {
                    var scratch = new DirectoryInfo(directory);
                    if (deleteScratch is null) scratch.Delete(recursive: true);
                    else deleteScratch(scratch);
                }
                catch (Exception cleanup) { failures.Add(cleanup); }
            }
            var failure = new AggregateException("Emission failed; CLI joined child and output read.", failures);
            try { error.WriteLine(failure.Flatten().Message); }
            catch (Exception diagnostic)
            {
                throw new AggregateException("Emission failed and final recovery diagnostic failed.", failure, diagnostic);
            }
            return 2;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or FormatException or InvalidOperationException or InvalidDataException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
        if (command == "lean-inputs")
        {
            if (arguments.Count != 3 || arguments[1] != "--paths-from"
                || string.IsNullOrWhiteSpace(arguments[2]))
            {
                error.WriteLine("usage: lean-inputs --paths-from <file|->");
                return 2;
            }
            try
            {
                foreach (var module in ScribeLeanInputs.Select(FindRepositoryRoot(workingDirectory),
                    ReadPaths(arguments[2], input)))
                    output.WriteLine(module);
                return 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or FormatException or InvalidOperationException)
            {
                error.WriteLine(exception.Message);
                return 2;
            }
        }
        if (command == "resources")
        {
            return ScribeResourceCommands.Run(arguments, workingDirectory,
                () => FindRepositoryRoot(workingDirectory), output, error);
        }

        if (command == "scripts")
        {
            try
            {
                return ScribeScriptVerifyCommands.Run(
                    arguments,
                    FindRepositoryRoot(workingDirectory),
                    input,
                    output,
                    error);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or ArgumentException or FormatException or InvalidOperationException)
            {
                error.WriteLine(exception.Message);
                return 2;
            }
        }

        if (command == "emit" && arguments.Count is >= 3 and <= 5
            && arguments[1] == "--paths-from"
            && !string.IsNullOrWhiteSpace(arguments[2])
            && arguments.Skip(3).All(static option => option is "--check" or "--scoped")
            && arguments.Skip(3).Distinct(StringComparer.Ordinal).Count() == arguments.Count - 3)
        {
            try
            {
                var repositoryRoot = FindRepositoryRoot(workingDirectory);
                var paths = ReadPaths(arguments[2], input);
                ImmutableArray<string>? scopedInputs = arguments.Contains("--scoped")
                    ? ScribeLeanInputs.Select(repositoryRoot, paths)
                    : null;
                if (paths.IsEmpty)
                {
                    output.WriteLine("emitted: 0 changed blueprint(s)");
                    return 0;
                }
                return ScribeEmitter.EmitPaths(
                    repositoryRoot,
                    paths,
                    arguments.Contains("--check"),
                    output,
                    error,
                    () => LeanCompiledArtifactReports.ReadScopedRepositoryFiles(repositoryRoot,
                        (scopedInputs ?? ScribeLeanInputs.Select(repositoryRoot, paths))
                            .Select(static module => module.Replace('.', '/') + ".lean")));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException
                    or FormatException or InvalidOperationException or InvalidDataException)
            {
                error.WriteLine(exception.Message);
                return 2;
            }
        }

        if (command == "emit")
        {
            error.WriteLine(arguments.Count == 1 || (arguments.Count == 2 && arguments[1] == "--check")
                ? "MissingPathsManifest: emit requires --paths-from <file|->" : Usage);
            return 2;
        }

        if (arguments is not (["filemap"] or ["filemap", "--check"]))
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            return FileMapEmitter.Emit(FindRepositoryRoot(workingDirectory), arguments.Count == 2, output, error);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }

    private const string Usage =
        "usage: dotnet run --project tools/StrataLint.Scribe -- "
        + "add-base-blocks [--base SOURCE] FILE... | lane-brief SCRATCH SPEC.json | split-stage-brief SCRATCH LANE WORKTREE BRANCH MODULE [NYXID_SEAT] | emit-selected | filemap [--check|--generated-artifacts|--actor-bindings] | lean-inputs [--affected] --paths-from <file|-> [--base <revision>] | emit --paths-from <file|-> [--scoped] [--check] "
        + "| content-check --scoped [--report <file>] --targets-from <file> --paths-from <file> "
        + "| resources pack --out <file> | resources verify --pack <file> "
        + "| resources release --out <directory> "
        + "| resources verify-release --dir <directory> [--total-sha256 <digest>] "
        + "| scripts verify [--paths-from <file|->] | search-brief SEAT_ID OUT [deep|quick] [WINDOW] | codex-search LETTER ROUND [deep|quick] [WINDOW]";

    /// <summary>
    /// The paths to judge. `-` reads them from standard input, which keeps the change's
    /// paths out of a temporary file the caller would then have to clean up.
    /// </summary>
    private static ImmutableArray<string> ReadPaths(string pathsFile, TextReader? input) =>
        MarkdownFormulaScope.ParsePaths(string.Equals(pathsFile, "-", StringComparison.Ordinal)
            ? (input ?? Console.In).ReadToEnd()
            : File.ReadAllText(pathsFile));

    private static string FindRepositoryRoot(string workingDirectory)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(workingDirectory));
             current is not null;
             current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "global.json"))
                && Directory.Exists(Path.Combine(current.FullName, "Blueprint")))
            {
                return current.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate a repository root containing global.json and Blueprint/.");
    }
}
