namespace StrataLint.Scribe;

internal static class SearchSections
{
    public static int Run(IReadOnlyList<string> arguments, TextWriter error)
    {
        if (arguments is not ["search-sections", var selection, var exclusions])
        {
            error.WriteLine("usage: search-sections SELECTION EXCLUSIONS");
            return 10;
        }

        try
        {
            using var selected = File.OpenRead(selection);
            using var excluded = File.OpenRead(exclusions);
            using var output = Console.OpenStandardOutput();
            output.WriteByte((byte)'\n');
            selected.CopyTo(output);
            output.WriteByte((byte)'\n');
            excluded.CopyTo(output);
            output.WriteByte((byte)'\n');
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(exception.Message);
            return 16;
        }
    }
}
