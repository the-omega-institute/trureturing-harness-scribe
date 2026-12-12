using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class MirrorContinuation
{
    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length < 10 || args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        try
        {
            int context = ResearchBriefContext.Open(directory, error, out _);
            if (context != 0) return context;
            string lane = args[0], suffix = args[1], envelope = args[2], tree = args[3], previous = args[4], round = args[8];
            var input = ContinuationInputs.Load(directory, lane, suffix, envelope, tree, previous);
            string mirrorRest = ContinuationInputs.Read(directory, args[5]);
            string targets = ContinuationInputs.Targets(string.Join(' ', args.Skip(9)));
            if (!Regex.IsMatch(round, @"\A[1-9][0-9]*\z")) return Reject(error, 13, "BRIEF_ERROR positive round required");
            string implementationPath = Path.Combine(directory, args[6]), mirrorPath = Path.Combine(directory, args[7]);
            if (StagedPreparation.PhysicalPath(implementationPath) == StagedPreparation.PhysicalPath(mirrorPath))
                return Reject(error, 13, "BRIEF_ERROR distinct output paths required");
            var conclusion = input.Conclusion;
            if (!conclusion.TryGetProperty("verdict", out var verdict) || verdict.ValueKind != JsonValueKind.String || !verdict.ValueEquals("reject") ||
                !conclusion.TryGetProperty("blocking_findings", out var findings) ||
                findings.ValueKind != JsonValueKind.Array || findings.GetArrayLength() == 0)
                return Reject(error, 13, "BRIEF_ERROR NO_BLOCKING_FINDINGS: rejected mirror required");
            var rows = new List<string>();
            foreach (var finding in findings.EnumerateArray())
            {
                if (finding.ValueKind != JsonValueKind.Object || new[] { "file_line", "claim", "fix" }
                    .Any(key => !finding.TryGetProperty(key, out var value) || !MirrorFindings.Truthy(value)))
                    return Reject(error, 13, "BRIEF_ERROR finding requires file_line, claim and fix");
                string Field(string name)
                {
                    if (!finding.TryGetProperty(name, out var value)) return "";
                    string text = value.ValueKind == JsonValueKind.String ? value.GetString()! : MirrorFindings.Format(value, json: true);
                    return text.Replace('\n', ' ');
                }
                rows.Add($"   - `{Field("file_line")}`: {Field("claim")}. Owner: `{Field("owner")}`. Fix: {Field("fix")}");
            }
            string Fill(string template) => Regex.Replace(LaneBrief.Template(template, "MirrorContinuation"), @"\{\{(\w+)\}\}", token => token.Groups[1].Value switch
            {
                "lane" => lane, "suffix" => suffix, "envelope" => envelope, "round" => round, "targets" => targets,
                "precondition" => ContinuationInputs.Precondition(tree, previous), "count" => rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "findings" => string.Join('\n', rows),
                _ => throw new InvalidDataException("unknown mirror continuation field: " + token.Value)
            });
            File.WriteAllText(implementationPath, Fill("Implementation") + "\n" + input.Previous);
            File.WriteAllText(mirrorPath, Fill("Mirror") + "\n" + mirrorRest);
            output.WriteLine($"CONT_OK {lane} {suffix} {rows.Count} {targets}");
            return 0;
        }
        catch (ContinuationInputs.InputException e) { return Reject(error, e.Code, e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
