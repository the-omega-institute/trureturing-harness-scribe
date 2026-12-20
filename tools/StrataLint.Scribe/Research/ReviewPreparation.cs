using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace StrataLint.Scribe;

internal static class ReviewPreparation
{
    private static readonly string[] Blocks = ["review-oprc-clarification", "review-verdict-use-block", "review-trigger-fields-block", "review-readonly-block"];
    private static readonly string[] Roles = ["architecture", "quality", "tests"];

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        string repository = Environment.GetEnvironmentVariable("SCRIBE_REVIEW_REPOSITORY") ?? directory;
        try
        {
            int initialized = StagedPreparation.Initialize(directory, error, out string scratch, out string main, repository);
            if (initialized != 0) return initialized;
            if (args is not [var lane, var pr, var branch, var worktree, _, var target, var seat])
                return Reject(error, 10, "PIPELINE_USAGE review.sh: expected 7 arguments");
            if (!StagedPreparation.IsName(lane)) return Reject(error, 13, "PIPELINE_INVALID_NAME " + lane);
            if (!File.Exists(Path.GetFullPath(target, directory)))
                return Reject(error, 11, "PIPELINE_INPUT_MISSING " + target);
            string briefDir = Path.Combine(scratch, "briefs");
            var blocks = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string block in Blocks)
            {
                string path = Path.Combine(briefDir, block + ".md");
                if (!File.Exists(path)) blocks[block] = Encoding.UTF8.GetBytes(LaneBrief.Template(block, "ReviewPreparation"));
                else
                {
                    blocks[block] = File.ReadAllBytes(path);
                    try { new UTF8Encoding(false, true).GetCharCount(blocks[block]); }
                    catch (DecoderFallbackException e)
                    {
                        error.WriteLine("BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message);
                        return Reject(error, 11, "PIPELINE_INPUT_MISSING ");
                    }
                }
            }
            var pull = ProcessOutput("gh", main, error, ["pr", "view", pr, "--json", "headRefOid", "-q", ".headRefOid"]);
            if (pull.Code != 0) return 3;
            string head = pull.Text;
            int alignment = Align(directory, worktree, branch, head, output, error);
            if (alignment != 0) return alignment;

            var environment = new Dictionary<string, string> { ["OP_SCRATCH"] = scratch, ["SCRIBE_REVIEW_REPOSITORY"] = repository };
            int rendered = StagedPreparation.RunSelected(repository, output, error, "review-briefs", "review-briefs", "review-briefs", args,
                (input, cwd, stdout, stderr) => ReviewBriefs.Run(input, cwd, stdout, stderr, scratch, repository), scratch, environment);
            if (rendered != 0) return rendered;
            string[] files = Roles.Select(role => Path.Combine(briefDir, $"review-{lane}-{role}.md")).ToArray();
            for (int i = 0; i < Roles.Length; i++)
            {
                using var file = new FileStream(files[i], FileMode.Append, FileAccess.Write);
                foreach (string block in Blocks)
                    if (block != "review-readonly-block" || Roles[i] != seat) file.Write(blocks[block]);
            }
            string remote = Path.Combine(briefDir, $"review-{lane}-{seat}.md");
            int mentions = File.ReadLines(remote).Count(line => line.Contains(head, StringComparison.Ordinal));
            output.WriteLine("head_mentions=" + mentions);
            if (mentions == 0) return 1;
            return StagedPreparation.RunSelected(repository, output, error, "review-revisions", "review-revisions", "apply-review-revisions", files,
                (input, cwd, stdout, stderr) => ReviewRevisions.Run(input, cwd, stdout, stderr, scratch), scratch, environment);
        }
        catch (FileNotFoundException e) { return Reject(error, 11, "PIPELINE_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "PIPELINE_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "PIPELINE_IO_ERROR " + e.Message); }
        catch (Win32Exception e) { return Reject(error, 12, "PIPELINE_TOOL_MISSING " + e.Message); }
    }

    private static int Align(string directory, string tree, string branch, string prHead, TextWriter output, TextWriter error)
    {
        (int Code, string Text) Git(params string[] args) =>
            ProcessOutput("git", directory, error, ["-C", tree, .. args]);
        var local = Git("rev-parse", "HEAD");
        if (local.Code != 0) return local.Code;
        var remote = Git("ls-remote", "origin", "refs/heads/" + branch);
        if (remote.Code != 0) return remote.Code;
        string branchHead = remote.Text.Split('\t')[0];
        if (branchHead.Length > 0 && branchHead != prHead)
        {
            output.WriteLine($"PR_HEAD_LAG pr={prHead} remote_branch={branchHead} (GitHub has not synced the push; wait and rerun)");
            return 6;
        }
        if (prHead == local.Text) return 0;
        var status = Git("status", "--porcelain");
        if (status.Code == 0 && status.Text.Length == 0 &&
            ProcessOutput("git", directory, TextWriter.Null, ["-C", tree, "merge-base", "--is-ancestor", prHead, local.Text]).Code == 0)
        {
            var reset = ProcessOutput("git", directory, error, ["-C", tree, "reset", "-q", "--keep", prHead], reset: true);
            if (reset.Code != 0) return reset.Code;
            output.WriteLine($"RESET {tree} {local.Text} -> {prHead}");
            return 0;
        }
        output.WriteLine($"HEAD_MISMATCH worktree={local.Text} pr={prHead}");
        return 4;
    }

    internal static (int Code, string Text) ProcessOutput(string tool, string directory, TextWriter error, string[] args, bool reset = false, int? timeoutMilliseconds = null)
    {
        var info = new ProcessStartInfo(tool)
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        if (reset) info.Environment["LEAN4_GUARDRAILS_BYPASS"] = "1";
        using var process = Process.Start(info)!;
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        if (timeoutMilliseconds is int timeout && !process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException($"{tool} timed out after {timeout / 1000} seconds");
        }
        process.WaitForExit();
        string text = stdout.GetAwaiter().GetResult();
        error.Write(stderr.GetAwaiter().GetResult());
        return (process.ExitCode, text.TrimEnd('\r', '\n'));
    }

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
