using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class LockRetryHead
{
    // Capture across horizontal separators, stopping at the command and Markdown boundaries.
    private const string Token = """[^\s\x1c-\x1f";&|)`]+""";
    private static readonly Regex TargetAssignment = new(
        """(?<![\p{L}\p{N}_])LEAN_TARGETS=(?:"([^"]*)"|'([^']*)'|(""" + Token + @"(?:(?:[^\S\r\n]|[\x1c-\x1f])+" + Token + ")*))");

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args is not [var lane, var suffix, var envelope, var tree, var previous, var destination] ||
            args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        try
        {
            int context = ResearchBriefContext.Open(directory, error, out _);
            if (context != 0) return context;
            var inputs = ContinuationInputs.Load(directory, lane, suffix, envelope, tree, previous);
            var conclusion = inputs.Conclusion;
            string rest = inputs.Previous;
            var assignment = Strings(conclusion).Select(text => TargetAssignment.Match(text)).FirstOrDefault(match => match.Success);
            if (assignment == null) return Reject(error, 13, "BRIEF_ERROR NO_TARGETS_IN_ENVELOPE");
            string value = assignment.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value;
            string targets = ContinuationInputs.Targets(value);
            string precondition = ContinuationInputs.Precondition(tree, previous);
            string head = Regex.Replace(LaneBrief.Template("Head", "StageARetry"), @"\{\{(\w+)\}\}", token => token.Groups[1].Value switch
            {
                "lane" => lane, "suffix" => suffix, "envelope" => envelope, "targets" => targets, "precondition" => precondition,
                _ => throw new InvalidDataException("unknown retry head field: " + token.Value)
            });
            File.WriteAllText(Path.GetFullPath(destination, directory), head + "\n" + rest);
            output.WriteLine($"HEAD_OK {lane} {suffix} {targets}");
            return 0;
        }
        catch (ContinuationInputs.InputException e) { return Reject(error, e.Code, e.Message); }
        catch (JsonException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT JSONDecodeError: " + e.Message); }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static IEnumerable<string> Strings(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
            yield return element.GetString()!;
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                foreach (var text in Strings(child))
                    yield return text;
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (string key in element.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal))
                foreach (var text in Strings(element.GetProperty(key)))
                    yield return text;
        }
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
