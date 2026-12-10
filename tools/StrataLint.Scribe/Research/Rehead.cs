using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Scribe;

internal static class Rehead
{
    private const string Anchor = "The independent pre-freeze mirror checked that head and approved it.";

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args is not [var headFile, var restFile, var outputFile, var oldHead, var newHead, var note] ||
            args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error,10,"BRIEF_ERROR invalid arguments; see module usage");

        try
        {
            string restPath = Path.GetFullPath(restFile, directory);
            if (!File.Exists(restPath)) return Reject(error, 11, "BRIEF_ERROR missing input: " + restFile);
            string rest = LaneBrief.Read(restPath);
            if (!IsSha(oldHead) || !IsSha(newHead))
                return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: expected two full lowercase Git SHAs");

            string headPath = Path.GetFullPath(headFile, directory);
            string head = LaneBrief.Read(headPath);
            int count = head.Split(oldHead, StringSplitOptions.None).Length - 1;
            if (count == 0) return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: ('old head absent', 0)");
            head = head.Replace(oldHead, newHead, StringComparison.Ordinal);
            int index = head.IndexOf(Anchor, StringComparison.Ordinal);
            if (index < 0 || head.IndexOf(Anchor, index + Anchor.Length, StringComparison.Ordinal) >= 0)
                return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: expected exactly one pre-freeze mirror approval");
            head = head.Replace(Anchor, $"The independent pre-freeze mirror ({note}) approves head `{newHead}`.", StringComparison.Ordinal);

            File.WriteAllText(headPath, head);
            File.WriteAllText(Path.GetFullPath(outputFile, directory), head + rest);
            output.WriteLine($"REHEAD_OK {count} {newHead}");
            return 0;
        }
        catch (DecoderFallbackException e) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + e.Message); }
        catch (FileNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (DirectoryNotFoundException e) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + e.Message); }
        catch (UnauthorizedAccessException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
        catch (IOException e) { return Reject(error, 16, "BRIEF_IO_ERROR " + e.Message); }
    }

    private static bool IsSha(string value) => Regex.IsMatch(value, @"\A[0-9a-f]{40}\z");

    private static int Reject(TextWriter writer, int code, string message)
    {
        writer.WriteLine(message);
        return code;
    }
}
