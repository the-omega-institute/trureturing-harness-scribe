using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StrataLint.Engine;
using static StrataLint.Scribe.ScopedReportInput.Route;

namespace StrataLint.Scribe.Tests;

[Collection("Scoped Report selection")]
public sealed class ScopedReportInstallationTests
{
    [Fact]
    public void ScopedCommandUsesTheInstalledDecision()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Blueprint", "D5"));
            File.WriteAllText(Path.Combine(root.FullName, "global.json"), "{}");
            const string selected = "Blueprint/D5/Extra.scribe.cs";
            const string missing = "Golden/Projection/missing.json";
            File.WriteAllText(Path.Combine(root.FullName, selected), "// Not executed");
            var targets = Path.Combine(root.FullName, "targets");
            var paths = Path.Combine(root.FullName, "paths");
            var reportPath = Path.Combine(root.FullName, "report.json");

            (int Code, string Output, string Error) Run(string target, string changes, bool report = false)
            {
                File.WriteAllText(targets, target);
                File.WriteAllText(paths, changes);
                var arguments = new List<string> { "content-check", "--scoped" };
                if (report) arguments.AddRange(["--report", reportPath]);
                arguments.AddRange(["--targets-from", targets, "--paths-from", paths]);
                using var output = new StringWriter();
                using var error = new StringWriter();
                var exit = ScribeCli.Run(arguments, root.FullName, output, error);
                return (exit, output.ToString(), error.ToString());
            }

            var library = Path.Combine(AppContext.BaseDirectory,
                "scribe-scoped-report-" + RuntimeInformation.RuntimeIdentifier);
            var installation = Environment.GetEnvironmentVariable("SCRIBE_SCOPED_REPORT_INSTALLATION")
                ?? (File.Exists(library) ? "paired" : "missing");
            if (installation is "missing" or "missing-export")
            {
                Assert.Equal(installation == "missing-export", File.Exists(library));
                if (installation == "missing-export")
                {
                    var handle = NativeLibrary.Load(library);
                    try
                    {
                        Assert.False(NativeLibrary.TryGetExport(handle, "scoped_report_input_v1", out _));
                    }
                    finally
                    {
                        NativeLibrary.Free(handle);
                    }
                }
                var refusal = (2, "", "Could not load the scoped Report decision library." + Environment.NewLine);
                using var missingRows = new ScopedReportInput.Rows();
                Assert.Equal(refusal.Item3, Assert.Throws<InvalidDataException>(
                    () => missingRows.Bind(default)).Message + Environment.NewLine);
                Assert.Equal(refusal, Run("", ""));
                Assert.Equal(refusal, Run("D5/Selected.lean\0", "", report: true));
                return;
            }

            Assert.True(installation is "paired" or "route-only", installation);
            var routeOnly = installation == "route-only";
            CheckNativeRoutes(library, routeOnly);
            CheckNonempty(root.FullName, reportPath, routeOnly, () => Run("D5/Selected.lean\0", "", report: true));
            if (routeOnly) return;

            using var rows = new ScopedReportInput.Rows();
            SelectedEmissionTests.CheckPublishedModule(rows);
            const string broken = missing + "\0" + selected + "\0";
            Assert.Equal((2, "", "nonempty Lean targets require --report" + Environment.NewLine),
                Run("D5/Selected.lean\0", broken));
            Assert.Equal((2, "", "omit --report when the Lean target manifest is empty" + Environment.NewLine),
                Run("", broken, report: true));
            Assert.Equal((2, "", "projection manifest is missing: " + missing + Environment.NewLine), Run("", broken));
            Assert.Equal((2, "", "selected Scribe definitions require Lean targets" + Environment.NewLine),
                Run("", selected + "\0"));
            Assert.Equal((0, "content-check: definitions=0" + Environment.NewLine +
                "markdown: judged=0 formula(s)=0 red=0" + Environment.NewLine, ""), Run("", ""));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void CheckNonempty(string root, string report, bool routeOnly,
        Func<(int Code, string Output, string Error)> run)
    {
        const string file = "D5/Selected.lean";
        const string source = "prelude\n";
        const string variable = "STRATALINT_REPORT_FACT_SELECTION";
        var previous = Environment.GetEnvironmentVariable(variable);
        Directory.CreateDirectory(Path.Combine(root, "D5"));
        var path = Path.Combine(root, file);
        File.WriteAllText(path, source);
        var snapshot = Assert.IsType<SnapshotDecodeOutcome.Decoded>(SnapshotDecoder.Decode(
            RawRepositorySnapshot.Create([RawRepositoryEntry.FromText(file, source)]))).Snapshot;
        RawLeanReportArtifact.WriteFile(report, snapshot, LeanAxiomReport.Create(
            new Dictionary<string, LeanFileReport> { [file] = new([], []) }));
        var singleton = File.ReadAllText(report);
        void Write(string schema) => File.WriteAllText(report,
            singleton.Replace("stratalint-raw-lean-report-v4", schema, StringComparison.Ordinal));

        var previousCommand = GitRepositorySnapshotReader.ReadCommand.Value;
        try
        {
            GitRepositorySnapshotReader.ReadCommand.Value = (program, cwd, arguments) =>
            {
                Assert.Equal("git", program);
                Assert.Equal(root, cwd);
                Assert.Contains("D5", arguments);
                if (arguments is ["ls-files", "--stage", "-z", "--", ..])
                    return Encoding.UTF8.GetBytes("100644 " + new string('a', 40) + " 0\t" + file + "\0");
                Assert.True(arguments is ["ls-files", "--others", "--exclude-standard", "-z", "--", ..]);
                return [];
            };
            var refusal = (2, "", "Could not load the scoped Report decision library." + Environment.NewLine);
            var success = (0, "emitted: 0 changed blueprint(s)" + Environment.NewLine +
                "content-check: definitions=0" + Environment.NewLine +
                "markdown: judged=0 formula(s)=0 red=0" + Environment.NewLine, "");
            Write("stratalint-scoped-lean-report-v2");
            Assert.Equal(routeOnly ? refusal : success, run());

            Write("stratalint-scoped-lean-report-facts-v1");
            var selection = Path.Combine(root, "selection.json");
            Environment.SetEnvironmentVariable(variable, selection);
            void Select(string digest) => File.WriteAllText(selection, JsonSerializer.Serialize(new
            {
                schema = "lean-report-fact-selection-v1",
                rows = new Dictionary<string, string> { ["D5.Selected"] = digest },
            }));
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(singleton)));
            Select(digest);
            Assert.Equal(routeOnly ? refusal : success, run());
            if (routeOnly) return;

            Select(new string('0', 64));
            File.AppendAllText(path, "\n");
            Assert.Equal((2, "", "Raw Lean report source hash does not match " + file + "." + Environment.NewLine), run());
            File.WriteAllText(path, source);
            Assert.Equal((2, "", "Scoped report differs from protected module: D5.Selected" + Environment.NewLine), run());
            Select(digest);
            Assert.Equal(success, run());
        }
        finally
        {
            GitRepositorySnapshotReader.ReadCommand.Value = previousCommand;
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private static void CheckNativeRoutes(string path, bool routeOnly)
    {
        var library = NativeLibrary.Load(path);
        try
        {
            Assert.Equal(!routeOnly, NativeLibrary.TryGetExport(library, "scoped_report_binding_v1", out _));
            var decide = Marshal.GetDelegateForFunctionPointer<ScopedReportInput.Decide>(
                NativeLibrary.GetExport(library, "scoped_report_input_v1"));
            uint[] counts = [0, 1, 2, int.MaxValue, (uint)int.MaxValue + 1, uint.MaxValue];
            foreach (var targets in counts)
            foreach (var paths in counts)
            foreach (var ready in new[] { false, true })
            foreach (var failed in new[] { false, true })
            {
                Assert.Equal(targets == 0 ? OmitReport : ReadReport, decide(targets, true, ready, failed, paths));
                var empty = !ready ? SelectDefinitions : failed ? SelectionFailure : paths > 0 ? RequireTargets : CheckEmpty;
                Assert.Equal(targets == 0 ? empty : RequireReport, decide(targets, false, ready, failed, paths));
            }
        }
        finally
        {
            NativeLibrary.Free(library);
        }

        Assert.Equal(ReadReport, ScopedReportInput.Resolve(1, true,
            () => throw new InvalidOperationException("Unexpected selection"), null));
        var failure = Assert.Throws<InvalidDataException>(() =>
            ScopedReportInput.Resolve(0, false, () => new(["selected"], "selection failed"), null));
        Assert.Equal("selection failed", failure.Message);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 7)]
    [InlineData(true, 3)]
    [InlineData(true, 8)]
    public void RejectsAnUnexpectedNativeReply(bool secondCall, int reply)
    {
        var error = Assert.Throws<InvalidDataException>(() => ScopedReportInput.Resolve(0, false, () => new([], null),
            (_, _, ready, _, _) => secondCall && !ready ? SelectDefinitions : (ScopedReportInput.Route)reply));
        Assert.Equal("Invalid scoped Report decision.", error.Message);
    }
}
