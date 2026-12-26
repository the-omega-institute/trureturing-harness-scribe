using System.Runtime.InteropServices;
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

            (int Code, string Output, string Error) Run(string target, string changes, bool report = false)
            {
                File.WriteAllText(targets, target);
                File.WriteAllText(paths, changes);
                var arguments = new List<string> { "content-check", "--scoped" };
                if (report) arguments.AddRange(["--report", Path.Combine(root.FullName, "absent.json")]);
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

            Assert.Equal("paired", installation);
            CheckNativeRoutes(library);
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

    private static void CheckNativeRoutes(string path)
    {
        var library = NativeLibrary.Load(path);
        try
        {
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
