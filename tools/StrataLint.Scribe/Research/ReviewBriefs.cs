using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class ReviewBriefs
{
    private const string LocalReply = "Return exactly one result envelope (shape at the end / contract appended).";
    private const string RemoteReply = "Return EXACTLY one JSON object inside a single ```json fence and nothing else (shape at the end); keep the reply under 12,000 characters.";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error, string? scratch = null, string? owner = null)
    {
        if (args is not [var lane, var pr, var branch, var worktree, var envelope, var targetFile, var remoteSeat] ||
            args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");

        scratch ??= Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(scratch)) return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        scratch = Path.GetFullPath(scratch, directory);
        if (!Directory.Exists(scratch)) return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + scratch);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !Regex.IsMatch(prefix, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);
        if (lane.Contains(Path.DirectorySeparatorChar))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + lane);

        try
        {
            string repository = owner ?? Environment.GetEnvironmentVariable("SCRIBE_REVIEW_REPOSITORY") ?? directory;
            string origin = ReadCommand(directory, error, "git", "-C", repository, "remote", "get-url", "origin");
            string slug = Regex.Replace(Regex.Replace(origin, @"^.*github\.com[:/]", ""), @"\.git$", "");
            if (remoteSeat is not ("architecture" or "quality"))
                return Reject(error, 13, $"BRIEF_ERROR NYXID_SEAT must be architecture or quality, got '{remoteSeat}'");
            string targetPath = Path.GetFullPath(targetFile, directory);
            if (!File.Exists(targetPath)) return Reject(error, 13, "BRIEF_ERROR missing required input: " + targetFile);

            string template = LaneBrief.Template("Review", "ReviewBriefs");
            Match yaml = Regex.Match(LaneBrief.Template("Implementation"), "```yaml\n(.*?)\n```", RegexOptions.Singleline);
            if (!yaml.Success) return Reject(error, 13, "BRIEF_ERROR no yaml GoalArtifact fence found in implementation template");
            string briefs = Directory.CreateDirectory(Path.Combine(scratch, "briefs")).FullName;
            string head = ReadCommand(directory, error, "git", "-C", worktree, "rev-parse", "HEAD");
            string files = ReadCommand(directory, error, "git", "-C", worktree, "diff", "--name-status", "origin/dev...HEAD");
            string title = ReadCommand(directory, error, "gh", "pr", "view", pr, "-R", slug, "--json", "title", "--jq", ".title");
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["__PR__"] = pr, ["__TITLE__"] = title, ["__GOAL_ARTIFACT__"] = yaml.Groups[1].Value.TrimEnd(),
                ["__BRANCH__"] = branch, ["__HEAD__"] = head, ["__TARGET__"] = LaneBrief.Read(targetPath).Trim(),
                ["__IMPL_ENVELOPE__"] = envelope, ["__FILES__"] = "\n" + files
            };
            foreach (string role in new[] { "architecture", "quality", "tests" })
            {
                values["__ROLE__"] = role;
                values["__BIAS__"] = LaneBrief.Template(role, "ReviewBriefs").TrimEnd('\n');
                values["__WORKTREE__"] = role == remoteSeat
                    ? $"n/a for this carrier — read the PR diff at https://github.com/the-omega-institute/trureturing/pull/{pr}/files and the raw files at https://raw.githubusercontent.com/the-omega-institute/trureturing/{head}/<path>; local paths are unreadable references"
                    : worktree;
                string roleTemplate = role == remoteSeat ? template.Replace(LocalReply, RemoteReply, StringComparison.Ordinal) : template;
                string text = Regex.Replace(roleTemplate, @"__[A-Z][A-Z0-9_]*__", match => values[match.Value]);
                string name = $"review-{lane}-{role}.md";
                File.WriteAllText(Path.Combine(briefs, name), text);
                output.WriteLine($"wrote {name} {Encoding.UTF8.GetByteCount(text)} bytes");
            }
            return 0;
        }
        catch (Win32Exception e) { return Reject(error, 12, "BRIEF_ERROR missing tool: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string ReadCommand(string directory, TextWriter error, string tool, params string[] args)
    {
        var info = new ProcessStartInfo(tool)
        {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = Process.Start(info)!;
        Task<string> stderr = child.StandardError.ReadToEndAsync();
        string value = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        error.Write(stderr.GetAwaiter().GetResult());
        if (child.ExitCode != 0) throw new IOException($"{tool} returned exit status {child.ExitCode}");
        return value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
    }

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
