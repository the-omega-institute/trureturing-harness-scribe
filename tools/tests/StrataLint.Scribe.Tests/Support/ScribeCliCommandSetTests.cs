using StrataLint.Scribe;

namespace StrataLint.Scribe.Tests;

public sealed class ScribeCliCommandSetTests
{
    [Fact]
    public void ScribeAssemblyHasAnExecutableEntryPoint()
    {
        var assembly = typeof(ScribeCli).Assembly;
        Assert.NotNull(assembly.EntryPoint);
        using var error = new StringWriter();
        Assert.Equal("StrataLint.Scribe.ScribeProgram", assembly.EntryPoint.DeclaringType!.FullName);
    }

    [Fact]
    public void ImplementedCommandsMatchTheLinkagePinnedSet()
    {
        var pinned = new[]
        {
            "add-base-blocks", "append-standing", "apply-review-revisions", "codex-search",
            "compact-search-exclusions", "content-check", "continuation-head", "emit", "emit-selected",
            "filemap", "fill-mirror-fixes", "final-ci-body", "fix-brief-door-base", "lane-brief",
            "lane-from-probe", "lean-inputs", "lock-retry-head", "mirror-fix-continuation",
            "prepare-codex-reviews", "prepare-review-round", "prepare-stage-b", "prepare-stage-briefs",
            "rehead", "resources", "resources release", "resources verify-release", "review-briefs",
            "rework-brief", "scripts", "search-brief", "search-sections", "seat-dispatch-brief",
            "seat-recovery-brief", "split-stage-brief", "stage-b-head", "standing-body",
        };

        Assert.Equal(
            pinned.OrderBy(static v => v, StringComparer.Ordinal),
            ScribeCli.ImplementedCommands.OrderBy(static v => v, StringComparer.Ordinal));
    }
}
