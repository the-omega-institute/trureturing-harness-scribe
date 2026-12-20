using System.Text;

namespace StrataLint.Scribe;

internal static class SeatRecoveryBrief
{
    public static int Run(IReadOnlyList<string> arguments, TextWriter error)
    {
        if (arguments is not ["seat-recovery-brief", var brief, var timestamp, var attempt, var flight, var worktree])
        {
            error.WriteLine("usage: seat-recovery-brief BRIEF UTC ATTEMPT FLIGHT WORKTREE");
            return 10;
        }

        try
        {
            using var output = Console.OpenStandardOutput();
            var note = $"> RESUME NOTE (orchestrator, {timestamp}) — this is ATTEMPT {attempt} of flight `{flight}`. The previous attempt(s) were killed externally by a host job teardown (not by a verdict). The worktree `{worktree}` may already contain their work: FIRST inspect `git status --porcelain`, `git log --oneline origin/dev..HEAD`, `ls Golden/Frozen/state/<module>.lean.json`, and `gh pr list --head <branch>`; then RESUME from the last completed step instead of starting over (a valid module state record means `make deposit` is done — never run it twice; if a PR already exists do not open a second one). Re-run a door only if its inputs changed since it last passed. If the tree is inconsistent (e.g. half-written Scribe/Markdown), say so and repair minimally. Keep the PR body focused on current results, evidence and unresolved obligations. Everything below is the original brief.\n\n";
            output.Write(Encoding.UTF8.GetBytes(note));
            using var body = File.OpenRead(brief);
            body.CopyTo(output);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(exception.Message);
            return 16;
        }
    }
}
