using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class StagedPreparation
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] BlockNames =
    [
        "compile-cost", "cost-gate", "definition-fidelity", "dossier-sections", "escape-audit",
        "gate-disclosure", "importer-repin", "lean-report", "library-locator", "mirror-import-rule",
        "mirror-module-admission", "mirror-proofshape", "mirror-reuse", "no-preflight", "opr-shape",
        "result-node", "reuse-sweep", "scribe-vocab", "stagea-scribe-build", "stagea-stop", "stageb-body-rules"
    ];

    internal static int RunSelected(string directory, TextWriter output, TextWriter error, string profile, string tool, string command, string[] arguments,
        Func<string[], string, TextWriter, TextWriter, int> standalone, string? workDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null,
        Func<ProcessStartInfo, (int ExitCode, string Output, string Error)>? execute = null)
    {
        workDirectory ??= directory;
        string scope = Path.GetFullPath(Path.Combine(directory, "Meta", profile));
        if (!File.Exists(Path.Combine(scope, "mise.toml"))) return standalone(arguments, workDirectory, output, error);
        workDirectory = Path.GetFullPath(workDirectory);
        var info = new ProcessStartInfo("mise")
        {
            WorkingDirectory = workDirectory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (environment != null)
            foreach (var option in environment) info.Environment[option.Key] = option.Value;
        // mise changes to the profile directory. Restore the caller's cwd after activation.
        string[] invocation = ["-C", scope, "exec", "http:trureturing-scribe-" + tool, "--",
            "/bin/sh", "-c", "cd \"$1\" && shift && exec \"$@\"", "sh", workDirectory,
            "trureturing-scribe", command, .. arguments];
        foreach (string arg in invocation) info.ArgumentList.Add(arg);
        try
        {
            var result = (execute ?? Execute)(info);
            output.Write(result.Output);
            error.Write(result.Error);
            return result.ExitCode;
        }
        catch (Win32Exception e) { return Reject(error, 127, "mise: " + e.Message); }
    }

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length != 2) return Reject(error, 10, "BRIEF_ERROR --lane-spec LANE NYXID_SEAT");
        try
        {
            int initialized = Initialize(directory, error, out string scratch, out _);
            if (initialized != 0) return initialized;
            string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
            string lane = args[0], briefs = Path.Combine(scratch, "briefs");
            if (!IsName(lane)) return Reject(error, 13, "PIPELINE_INVALID_NAME " + lane);
            string specPath = Path.Combine(scratch, "lanes", lane + ".json");
            foreach (string path in new[] { specPath, Path.Combine(briefs, "goal-artifact.yaml") })
                if (!File.Exists(path)) return Reject(error, 11, "PIPELINE_INPUT_MISSING " + path);
            if (!string.IsNullOrEmpty(prefix) && !char.IsAsciiLetterOrDigit(prefix[0]))
            {
                error.WriteLine("BRIEF_ERROR invalid name: " + prefix);
                return Reject(error, 11, "PIPELINE_INPUT_MISSING ");
            }
            var blocks = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                foreach (string name in BlockNames)
                {
                    string file = name + "-block", local = Path.Combine(briefs, file + ".md");
                    blocks[name] = File.Exists(local) ? Utf8.GetString(File.ReadAllBytes(local)) : Resource(file);
                }
            }
            catch (DecoderFallbackException ex)
            {
                error.WriteLine("BRIEF_INVALID_INPUT UnicodeDecodeError: " + ex.Message);
                return Reject(error, 11, "PIPELINE_INPUT_MISSING ");
            }

            int generated = RunSelected(directory, output, error, "lane-brief", "lane-brief", "lane-brief", [scratch, specPath], LaneBrief.Run);
            if (generated != 0) return generated;
            using var spec = JsonDocument.Parse(LaneBrief.Read(specPath));
            string Field(string key) => spec.RootElement.GetProperty(key).GetString()!;
            int split = RunSelected(directory, output, error, "stage-brief-split", "stage-split", "split-stage-brief",
                [scratch, lane, Field("worktree"), Field("branch"), Field("module"), args[1]], StageBriefSplit.Run);
            if (split != 0) return split;
            string stem = Path.Combine(briefs, "impl-op-w1-" + lane);
            string stageA = stem + ".stageA.md", stageB = stem + ".stageB.md", mirror = Path.Combine(briefs, "mirror-check-" + lane + ".md");
            Patch(stem + ".md", stageA, stageB, mirror, blocks, output);
            int updated = RunSelected(directory, output, error, "brief-door-base", "brief-door-base", "fix-brief-door-base", [stageA, stageB, mirror], BriefDoorBase.Run);
            if (updated != 0) return updated;
            if (!LaneBrief.Read(mirror).Contains("Reuse spot-check before the freeze", StringComparison.Ordinal))
                File.AppendAllText(mirror, blocks["mirror-reuse"], Utf8);
            return 0;
        }
        catch (InvalidDataException e) { return Reject(error, 1, "AssertionError: " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "PIPELINE_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "PIPELINE_IO_ERROR " + e.Message); }
        catch (Win32Exception) { return Reject(error, 12, "PIPELINE_TOOL_MISSING git"); }
    }

    internal static int Initialize(string directory, TextWriter error, out string scratch, out string main, string? checkout = null)
    {
        scratch = main = "";
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix) && !IsName(prefix))
            return Reject(error, 13, "PIPELINE_INVALID_NAME " + prefix);
        foreach (string variable in new[] { "OP_POLL_SECONDS", "OP_LOCK_ROUNDS" })
        {
            string? setting = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(setting) && !setting.All(char.IsAsciiDigit))
                return Reject(error, 13, $"PIPELINE_INVALID_INPUT {variable} must be a nonnegative integer");
        }
        string? value = Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(value)) return Reject(error, 11, "PIPELINE_INPUT_MISSING OP_SCRATCH");
        scratch = Path.GetFullPath(value, directory);
        foreach (string folder in new[] { "briefs", "results", "logs", "preset", "waiters" })
            Directory.CreateDirectory(Path.Combine(scratch, folder));
        scratch = PhysicalPath(scratch);
        return CheckCheckout(checkout ?? directory, error, out main);
    }

    internal static bool IsName(string name) => name is not ("" or "." or "..") &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    internal static string PhysicalPath(string path) => PhysicalPath(path, new HashSet<string>(StringComparer.Ordinal));

    private static string PhysicalPath(string path, HashSet<string> links)
    {
        string resolved = Path.GetPathRoot(path)!;
        foreach (string part in path[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                resolved = Path.GetDirectoryName(resolved) ?? resolved;
                continue;
            }
            var entry = new FileInfo(Path.Combine(resolved, part));
            if (entry.LinkTarget is not string target)
            {
                resolved = entry.FullName;
                continue;
            }
            if (!links.Add(entry.FullName)) throw new IOException("symbolic link loop at " + entry.FullName);
            resolved = PhysicalPath(Path.Combine(resolved, target), links);
            links.Remove(entry.FullName);
        }
        return resolved;
    }

    internal static int CheckCheckout(string directory, TextWriter error, out string main,
        Func<ProcessStartInfo, (int ExitCode, string Output, string Error)>? execute = null)
    {
        string Git(string cwd, params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string a in args) info.ArgumentList.Add(a);
            var result = (execute ?? Execute)(info);
            error.Write(result.Error);
            return result.ExitCode == 0 ? result.Output : "";
        }
        main = "";
        const string worktree = "worktree ";
        string[] records = Git(directory, "worktree", "list", "--porcelain", "-z").Split("\0\0");
        string[] first = records[0].Split('\0');
        if (!first[0].StartsWith(worktree, StringComparison.Ordinal))
            return Reject(error, 16, "PIPELINE_MAIN_CHECKOUT cannot read first worktree");
        if (!first.Contains("bare"))
        {
            string primary = first[0][worktree.Length..];
            if (!Directory.Exists(primary) || Git(primary, "rev-parse", "--is-bare-repository").TrimEnd('\r', '\n') != "false")
                return Reject(error, 11, "PIPELINE_MAIN_CHECKOUT first worktree is not a non-bare checkout");
            main = primary;
            return 0;
        }

        const string insideWorktree = "true\n";
        const string unregistered = "PIPELINE_MAIN_CHECKOUT caller is not a registered non-bare checkout";
        string caller = Git(directory, "rev-parse", "--is-inside-work-tree", "--show-toplevel");
        if (!caller.StartsWith(insideWorktree, StringComparison.Ordinal) || !caller.EndsWith('\n'))
            return Reject(error, 11, unregistered);
        caller = caller[insideWorktree.Length..^1];
        if (!Path.IsPathFullyQualified(caller) || !Directory.Exists(caller))
            return Reject(error, 11, unregistered);
        caller = PhysicalPath(caller);

        foreach (string record in records.Skip(1))
        {
            string[] fields = record.Split('\0');
            if (!fields[0].StartsWith(worktree, StringComparison.Ordinal) || fields.Contains("bare") ||
                fields.Any(field => field == "prunable" || field.StartsWith("prunable ", StringComparison.Ordinal)))
                continue;
            string path = fields[0][worktree.Length..];
            if (Path.IsPathFullyQualified(path) && PhysicalPath(path) == caller)
            {
                main = caller;
                return 0;
            }
        }
        return Reject(error, 11, unregistered);
    }

    private static (int ExitCode, string Output, string Error) Execute(ProcessStartInfo info)
    {
        using var child = Process.Start(info)!;
        Task<string> stdout = child.StandardOutput.ReadToEndAsync(), stderr = child.StandardError.ReadToEndAsync();
        child.WaitForExit();
        return (child.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string Resource(string name) => LaneBrief.Template(name, "StagedPreparation");
    private static int Reject(TextWriter writer, int code, string message) { writer.WriteLine(message); return code; }

    private static void Patch(string implFile, string stageA, string stageB, string mirror, Dictionary<string,string> blocks, TextWriter output)
    {
        string impl = LaneBrief.Read(implFile), a = LaneBrief.Read(stageA), b = LaneBrief.Read(stageB), m = LaneBrief.Read(mirror);
        void Append(ref string text, string key, string heading)
        {
            if (!text.Contains(heading, StringComparison.Ordinal)) text += blocks[key];
        }
        b = b.Replace("`git push -u origin", "`LEAN4_GUARDRAILS_BYPASS=1 git push -u origin", StringComparison.Ordinal)
            .Replace("Then `make pr-open", "Then `LEAN4_GUARDRAILS_BYPASS=1 make pr-open", StringComparison.Ordinal) + Resource("PushVerification");
        int start = new[] { "## Escape-audit registration", "## Scribe binders", "## What the settlement shows" }
            .Select(h => impl.IndexOf(h, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        int end = impl.IndexOf("\n## Steps", StringComparison.Ordinal);
        if (start < 0 || start >= end) throw new InvalidDataException("extra sections not found in impl brief");
        b += "\n\n" + impl[start..end].Trim() + "\n";
        int layout = b.IndexOf("## Round-1 review layout", StringComparison.Ordinal);
        if (layout >= 0)
        {
            int next = b.IndexOf("\n## ", layout + 5, StringComparison.Ordinal);
            if (next < 0) next = b.Length;
            string section = b[layout..next];
            if (section.Contains("`architecture nyxid-oracle", StringComparison.Ordinal) || section.Contains("`quality nyxid-oracle", StringComparison.Ordinal))
                b = b[..layout] + Resource("RoundOne") + b[next..];
        }
        Append(ref b, "compile-cost", "Compile-cost readings in the PR body");
        Append(ref b, "gate-disclosure", "Local gate result in the PR body");
        Append(ref b, "definition-fidelity", "Definition fidelity before the door");
        File.WriteAllText(stageB, b, Utf8);
        output.WriteLine("stageB patched");

        if (!a.Contains("One lean-report producer per machine", StringComparison.Ordinal))
        {
            string slot = blocks["lean-report"].Replace("\r\n","\n", StringComparison.Ordinal).Replace('\r','\n')
                .Split("\n## One row per reading", 2, StringSplitOptions.None)[0].Trim();
            a = BeforeSteps(a, slot + "\n");
            output.WriteLine("stageA slot block added");
        }
        if (!a.Contains("No lean report in Stage A", StringComparison.Ordinal))
        {
            a = BeforeSteps(a, Resource("NoStageAReport"));
            output.WriteLine("stageA: no-report section added");
        }
        const string oldMirror = "(regenerate it yourself with `make emit` if missing; emit is idempotent and does not freeze anything)";
        if (m.Contains(oldMirror, StringComparison.Ordinal))
        {
            m = m.Replace(oldMirror, "(Stage A does not emit: judge the `.scribe.cs` against the Lean source formula by formula, and do NOT run a Lean report or `make emit` — the Stage B door emits the `.md`)", StringComparison.Ordinal);
            output.WriteLine("mirror: no-emit wording");
        }
        a += blocks["no-preflight"]; b += blocks["no-preflight"];
        Append(ref a, "reuse-sweep", "Reuse sweep before the door");
        Append(ref a, "dossier-sections", "Problems dossier sections (binding)");
        Append(ref a, "scribe-vocab", "Scribe prose vocabulary (binding");
        Append(ref a, "result-node", "The settling result node (binding)");
        Append(ref b, "result-node", "The settling result node (binding)");
        Append(ref m, "result-node", "The settling result node (binding)");
        Append(ref b, "importer-repin", "Frozen importers of published owners (binding)");
        Append(ref a, "stagea-scribe-build", "Scribe build before mirror-ready (binding)");
        Append(ref a, "definition-fidelity", "Definition fidelity before the door");
        Append(ref m, "definition-fidelity", "Definition fidelity before the door");
        output.WriteLine("definition-fidelity block present");
        Append(ref m, "mirror-proofshape", "Proof-shape findings need a compiled route");
        Append(ref m, "mirror-module-admission", "Module admission before freeze (binding, every lane)");
        Append(ref m, "mirror-import-rule", "## Import rule (binding, every lane)");
        Append(ref a, "library-locator", "Library note locator");
        Append(ref b, "library-locator", "Library note locator");
        Append(ref m, "library-locator", "Library note locator");
        output.WriteLine("library-locator block present");
        Append(ref b, "stageb-body-rules", "PR body and audit-comment rules");
        Append(ref a, "opr-shape", "Delivery shape for open-problem-resolution");
        if (!a.Contains("Stopping rule (binding)", StringComparison.Ordinal))
        {
            a += blocks["stagea-stop"];
            output.WriteLine("stageA stop rule added");
        }
        b = b.Replace("MESSAGE=<that file> AUTO_MERGE=0`; report `PR_WATCH_RESULT` and the PR number.",
            "MESSAGE=<that file> DRAFT=1` (the PR stays a Draft until the review triplet approves, so nobody can merge it mid-review); then run `make pr-watch PR=<n> HEAD_SHA=<head>` and report its `PR_WATCH_RESULT` line and the PR number.", StringComparison.Ordinal)
            .Replace("push and `make pr-open AUTO_MERGE=0`.", "push and `make pr-open DRAFT=1`.", StringComparison.Ordinal);
        output.WriteLine("stageB draft PR rule set");
        if (!Regex.IsMatch(a, @"^## Compile-cost gate \(binding before Stage B", RegexOptions.Multiline))
        {
            a += "\n" + blocks["cost-gate"];
            output.WriteLine("stageA cost gate added");
        }
        if (!Regex.IsMatch(b, @"## Escape audit \(CLAUDE.md"))
        {
            b += "\n" + blocks["escape-audit"];
            output.WriteLine("stageB escape-audit block added");
        }
        File.WriteAllText(stageA, a, Utf8); File.WriteAllText(stageB, b, Utf8); File.WriteAllText(mirror, m, Utf8);
    }

    private static string BeforeSteps(string text, string addition)
    {
        int i = text.IndexOf("\n## Steps", StringComparison.Ordinal);
        if (i < 0) throw new InvalidDataException("no Steps in stage A");
        return text.Insert(i, "\n\n" + addition);
    }
}
