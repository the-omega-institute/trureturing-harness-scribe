using System.Resources;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class LaneBrief
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] Fields = ["lane", "title", "worktree", "branch", "module", "gid", "target_md", "commit_subject"];
    internal sealed class BriefInputException(string message) : Exception(message);

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length != 2 || args.Any(a => a.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        string scratch = DisplayPath(args[0]);
        if (!Directory.Exists(Path.Combine(directory, args[0])))
            return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + args[0]);
        try
        {
            string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
            if (!string.IsNullOrEmpty(prefix)) RequireName(prefix);
            string specPath = Path.Combine(directory, args[1]);
            if (!File.Exists(specPath))
                return Reject(error, 11, "BRIEF_ERROR missing input: " + args[1]);
            var spec = ReadSpec(Read(specPath));
            string goal = Read(Path.Combine(directory, scratch, "briefs", "goal-artifact.yaml"));
            string rendered = Render(spec, scratch, goal, Environment.GetEnvironmentVariable("OP_PROVENANCE_MD") ?? "");
            string file = Path.Combine(scratch, "briefs", $"impl-op-w1-{spec["lane"]}.md");
            if (scratch == ".") file = Path.Combine("briefs", Path.GetFileName(file));
            File.WriteAllText(Path.Combine(directory, file), rendered, Utf8);
            output.WriteLine($"{file} {rendered.EnumerateRunes().Count()}");
            return 0;
        }
        catch (BriefInputException e) { return Reject(error, 13, "BRIEF_ERROR " + e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (InvalidDataException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static string DisplayPath(string path)
    {
        string prefix = path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith("///", StringComparison.Ordinal) ? "//" :
            Path.IsPathRooted(path) ? "/" : "";
        string displayed = prefix + string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(segment => segment != "."));
        return displayed.Length == 0 ? "." : displayed;
    }

    internal static string Read(string path) =>
        Utf8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static string Template(string name, string group = "LaneBrief")
    {
        using var source = typeof(LaneBrief).Assembly.GetManifestResourceStream(group + "." + name + ".md")
            ?? throw new MissingManifestResourceException("Missing brief template " + group + "." + name);
        using var reader = new StreamReader(source, Utf8);
        return reader.ReadToEnd();
    }

    private static void RequireName(string name)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            throw new BriefInputException("invalid name: " + name);
    }

    internal static Dictionary<string, string> ReadSpec(string json)
    {
        using var parsed = JsonDocument.Parse(json);
        if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("AttributeError: lane specification must be an object");
        var spec = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string field in Fields)
        {
            if (!parsed.RootElement.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text)
                throw new BriefInputException("lane field required: " + field);
            spec.Add(field, text);
        }
        RequireName(spec["lane"]);
        if (!Regex.IsMatch(spec["module"], @"\AD5(?:/[A-Za-z_][A-Za-z0-9_]*)+\z"))
            throw new BriefInputException("one extension-free D5 module path required");
        if (!spec["gid"].StartsWith(spec["module"] + ".", StringComparison.Ordinal))
            throw new BriefInputException("GID must belong to the settling module");
        return spec;
    }

    private static string Segment(string source, string pattern, string replacement)
    {
        var match = Regex.Match(source, pattern, RegexOptions.Singleline);
        if (!match.Success) throw new BriefInputException("anchor not found: " + pattern);
        return string.Concat(source.AsSpan(0, match.Index), replacement, source.AsSpan(match.Index + match.Length));
    }

    private static string Render(IReadOnlyDictionary<string, string> spec, string scratch, string goal, string provenance)
    {
        int newline = goal.IndexOf('\n');
        if (newline < 0) throw new InvalidDataException("IndexError: list index out of range");
        // The original goal document has a wrapper line and two spaces of indentation.
        string[] lines = Regex.Split(goal[(newline + 1)..], @"\r\n|[\n\r\v\f\x1c-\x1e\x85\u2028\u2029]");
        string content = string.Join('\n', lines.Select(line => line.StartsWith("  ", StringComparison.Ordinal) ? line[2..] : line)).TrimEnd();
        string brief = Segment(Template("Implementation"), @"\A# .*?\n",
            $"# sshx implementation-seat brief — lane `op-{spec["lane"]}` — {spec["title"]} (probe-verified; same-PR deposit; open the PR, no auto-merge)\n");
        var yaml = new Regex(@"(## GoalArtifact \(complete; cite in visible_inputs\)\n```yaml\n).*?(\n```)", RegexOptions.Singleline);
        brief = yaml.Replace(brief, m => m.Groups[1].Value + content + m.Groups[2].Value, 1);
        string worktree = Regex.Replace(Template("Worktree"), @"\{\{(worktree|branch)\}\}", m => spec[m.Groups[1].Value]);
        brief = Segment(brief, @"## Worktree\n.*?(?=\n## )", worktree);
        brief = Segment(brief, @"## Target \(probe-verified\)\n.*?(?=\n## Steps)", "## Target (probe-verified)\n" + spec["target_md"].TrimEnd() + "\n");
        brief = brief.Replace("D5/S3/PrimeForms/PrimaryPseudoperfectPorts", spec["module"], StringComparison.Ordinal);
        brief = Segment(brief, @"\n5\. \*\*Deposit\*\*.*?(?=\n6\. ONE builder commit)",
            Template("Deposit").Replace("{{gid}}", spec["gid"], StringComparison.Ordinal));
        brief = brief.Replace("with subject `formalize: deposit PrimaryPseudoperfectPorts (PZG 4.91–4.95)`",
            $"with subject `{spec["commit_subject"]}`", StringComparison.Ordinal);
        brief = brief.Replace("lane/math/op-w1-ppn", spec["branch"], StringComparison.Ordinal)
            .Replace("pr-op-w1-ppn.md", $"pr-op-{spec["lane"]}.md", StringComparison.Ordinal);
        brief = Segment(brief, @"\n1′\. \*\*Classify before implementation.*?(?=\n2\. \*\*Module\*\*)", Template("Classification"));
        brief = brief.Replace("<<OP_SCRATCH>>", scratch, StringComparison.Ordinal);
        foreach (string obsolete in new[] { "PrimaryPseudoperfect", "op-w1-ppn", "857a54840bc4" })
            if (brief.Contains(obsolete, StringComparison.Ordinal))
                throw new BriefInputException($"leftover template token '{obsolete}'");
        return Segment(brief, @"\n## Steps", Template("ResearchDiscipline") + provenance + "\n## Steps");
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
