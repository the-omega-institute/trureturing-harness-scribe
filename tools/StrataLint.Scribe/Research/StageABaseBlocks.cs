using System.Text;

namespace StrataLint.Scribe;

internal static class StageABaseBlocks
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] SectionStarts =
        ["**Public surface is deliberate.**", "**Imports are minimal", "**Provenance is typed"];

    internal static int Run(string[] args, string directory, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args.Any(arg => arg.StartsWith("--invalid", StringComparison.Ordinal)))
            return Reject(error, 10, "BRIEF_ERROR invalid arguments; see module usage");
        if (args is ["--selftest"])
            return SelfTest(output);
        string? scratch = Environment.GetEnvironmentVariable("OP_SCRATCH");
        if (string.IsNullOrEmpty(scratch))
            return Reject(error, 11, "BRIEF_ERROR OP_SCRATCH required");
        string scratchPath = Path.GetFullPath(scratch, directory);
        if (!Directory.Exists(scratchPath))
            return Reject(error, 11, "BRIEF_ERROR scratch directory missing: " + scratchPath);
        string? prefix = Environment.GetEnvironmentVariable("OP_NAME_PREFIX");
        if (!string.IsNullOrEmpty(prefix)
            && (!char.IsAsciiLetterOrDigit(prefix[0]) || !prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return Reject(error, 13, "BRIEF_ERROR invalid name: " + prefix);
        bool custom = args[0] == "--base";
        if (custom && args.Length < 3)
            return Reject(error, 10, "BRIEF_ERROR --base SOURCE requires at least one output file");
        try
        {
            string source = custom ? Read(Path.GetFullPath(args[1], directory)) : DefaultSource();
            string[] sections = ExtractSections(source);
            foreach (string file in args.Skip(custom ? 2 : 0))
            {
                string path = Path.GetFullPath(file, directory);
                string original = Read(path);
                (string rendered, int added) = Insert(original, sections, file);
                File.WriteAllBytes(path, Utf8.GetBytes(rendered));
                output.WriteLine($"{file} blocks added: {added}");
            }
            return 0;
        }
        catch (FileNotFoundException ex) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + ex.Message); }
        catch (DirectoryNotFoundException ex) { return Reject(error, 11, "BRIEF_INPUT_MISSING " + ex.Message); }
        catch (InvalidDataException ex) { return Reject(error, 13, "BRIEF_INVALID_INPUT AssertionError: " + ex.Message); }
        catch (DecoderFallbackException ex) { return Reject(error, 13, "BRIEF_INVALID_INPUT UnicodeDecodeError: " + ex.Message); }
        catch (IOException ex) { return Reject(error, 16, "BRIEF_IO_ERROR " + ex.Message); }
        catch (UnauthorizedAccessException ex) { return Reject(error, 16, "BRIEF_IO_ERROR " + ex.Message); }
    }

    // Python's read_text accepts Unix, Windows and old Mac line endings; the UTF-8 BOM is content.
    private static string Read(string path) => Utf8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string DefaultSource()
    {
        using Stream resource = typeof(StageABaseBlocks).Assembly.GetManifestResourceStream("StageABaseSections.md")
            ?? throw new InvalidDataException("Missing Stage A base sections");
        using var reader = new StreamReader(resource, Utf8);
        // The historical extractor includes the blank separator after the last shipped paragraph.
        return reader.ReadToEnd() + "\n";
    }

    private static string[] ExtractSections(string source)
    {
        return SectionStarts.Select(key =>
        {
            int start = source.IndexOf(key, StringComparison.Ordinal);
            if (start < 0) throw new InvalidDataException(key);
            int stop = source.IndexOf("\n\n", start, StringComparison.Ordinal) + 2;
            return stop <= start ? string.Empty : source[start..stop];
        }).ToArray();
    }

    private static (string Text, int Added) Insert(string text, string[] sections, string file)
    {
        int heading = text.IndexOf("## Steps", StringComparison.Ordinal);
        if (heading < 0) throw new InvalidDataException(file);
        int position = text.IndexOf('\n', heading) + 1;
        int added = 0;
        foreach (string section in sections)
        {
            string prefix = string.Concat(section.EnumerateRunes().Take(30));
            if (text.Contains(prefix, StringComparison.Ordinal)) continue;
            text = text.Insert(position, "\n" + section);
            ++added;
        }
        return (text, added);
    }

    private static int SelfTest(TextWriter output)
    {
        string[] sections = ExtractSections(DefaultSource());
        var (text, added) = Insert("## Steps\n", sections, "selftest");
        if (added != 3 || Insert(text, sections, "selftest") != (text, 0))
            throw new InvalidDataException("Stage A self-test failed");
        output.WriteLine("BRIEF_SELFTEST tool=add_base_blocks.py failed=0");
        return 0;
    }

    private static int Reject(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}
