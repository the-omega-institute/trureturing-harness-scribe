using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class BriefDoorBase
{
    private const string Note = "`origin/dev` is one remote-tracking ref shared by every worktree on this machine, and other seats fetch it while your build runs, so an ancestry check against it fails even when your merge is current. `git merge-base HEAD origin/dev` is the dev commit your tree actually merged and is always an ancestor of HEAD: pass that SHA as `BASE`. Freshness against the latest dev is the CI merge-tree check, not the door.";
    private const string OldLayout = "Round 1 seat layout at `HEAD`: quality nyxid-oracle / ChatGPT Pro, architecture codex-cli, tests codex-cli; `tests` is never nyxid-oracle.";
    private const string NewLayout = "Round 1 seat layout at `HEAD`: architecture codex-cli, quality codex-cli, tests codex-cli. Review seats are verification seats, which CLAUDE.md §5.11 assigns to codex-cli only (nyxid-oracle takes reasoning tasks), so the round is judged by a single model family. No model-diversity claim is made for this round.";
    private const string MergeBase = "B=\"$(git merge-base HEAD origin/dev)\"";
    private static readonly Regex Deposit = new(
        @"git merge-base --is-ancestor origin/dev HEAD && make (deposit-uncovered|deposit) (GID=[^\s\x1c-\x1f]+?|ATOM_ID=[^\s\x1c-\x1f]+ GID=[^\s\x1c-\x1f]+?) BASE=origin/dev");
    private static readonly Regex PinnedDepositLine = new(
        "\n    " + Regex.Escape(MergeBase) + @" && make deposit[^\n]*\n");
    private static readonly Regex DrawnLayout = new(
        @"the brief[\s\x1c-\x1f]+names which seat is nyxid-oracle for round 1 \(the orchestrator draws it before dispatching you\); write[\s\x1c-\x1f]+`architecture nyxid-oracle / ChatGPT Pro, quality codex-cli, tests codex-cli` \(or the drawn variant\)");
    private static readonly Regex MovingRef = new("BASE=origin/dev|is-ancestor origin/dev HEAD");

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        if (args is ["--selftest"])
        {
            if (Rewrite("make gate BASE=\"$(git rev-parse origin/dev^{commit})\"\n") != "make gate BASE=\"$(git merge-base HEAD origin/dev)\"\n")
                return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: door base golden output");
            output.WriteLine("BRIEF_SELFTEST tool=fix_door_base.py failed=0");
            return 0;
        }
        string? scratch = Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(scratch))
            return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        if (!Directory.Exists(Path.Combine(directory, scratch)))
            return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + Path.GetFullPath(scratch, directory));
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !Regex.IsMatch(prefix, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);

        try
        {
            foreach (string file in args)
            {
                string path = Path.Combine(directory, file);
                string original = LaneBrief.Read(path);
                string updated = Rewrite(original);
                File.WriteAllText(path, updated);
                string state = original == updated ? "unchanged" : "changed";
                int left = MovingRef.Matches(updated).Count(match => CountsAsMovingRef(match, updated));
                output.WriteLine($"{Path.GetFileName(file)} {state} moving_ref_left {left}");
            }
            return 0;
        }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string Rewrite(string text)
    {
        text = Deposit.Replace(text, match => $"{MergeBase} && make {match.Groups[1].Value} {match.Groups[2].Value} BASE=\"$B\"")
            .Replace("verify `git merge-base --is-ancestor origin/dev HEAD`,", $"pin `{MergeBase}` (the dev commit this tree merged),", StringComparison.Ordinal)
            .Replace("make gate BASE=\"$(git rev-parse origin/dev^{commit})\"", "make gate BASE=\"$(git merge-base HEAD origin/dev)\"", StringComparison.Ordinal);
        if (text.Contains("BASE=\"$B\"", StringComparison.Ordinal) &&
            !text.Contains("Freshness against the latest dev is the CI merge-tree check, not the door.", StringComparison.Ordinal))
            text = PinnedDepositLine.Replace(text, match => match.Value + "\n" + Note + "\n", 1);
        return DrawnLayout.Replace(text, "every review seat is codex-cli (CLAUDE.md §5.11); write the round-1 layout line exactly as this brief gives it")
            .Replace(OldLayout, NewLayout, StringComparison.Ordinal);
    }

    private static bool CountsAsMovingRef(Match match, string text)
    {
        // The legacy word boundary after dev uses Python's Unicode alphanumerics plus underscore.
        int end = match.Index + match.Length;
        if (match.Value[0] != 'B' || end == text.Length) return true;
        Rune next = Rune.GetRuneAt(text, end);
        return next.Value != '_' && !Rune.IsLetterOrDigit(next)
            && Rune.GetUnicodeCategory(next) is not (UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber);
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
