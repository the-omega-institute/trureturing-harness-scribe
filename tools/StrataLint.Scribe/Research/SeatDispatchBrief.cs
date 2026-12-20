using System.Text;

namespace StrataLint.Scribe;

internal static class SeatDispatchBrief
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static int Run(IReadOnlyList<string> arguments, TextWriter error)
    {
        if (arguments is not ["seat-dispatch-brief", var brief, var safety, var flight] ||
            flight.Length != 24 || !flight.All(c => char.IsAsciiHexDigit(c) && !char.IsUpper(c)))
        {
            error.WriteLine("usage: seat-dispatch-brief BRIEF SAFETY FLIGHT");
            return 10;
        }

        try
        {
            using var output = Console.OpenStandardOutput();
            using var body = File.OpenRead(brief);
            body.CopyTo(output);
            output.WriteByte((byte)'\n');
            ReadOnlySpan<byte> remaining = File.ReadAllBytes(safety);
            byte[] replacement = Encoding.ASCII.GetBytes(flight);
            var locale = new[] { "LC_ALL", "LC_CTYPE", "LANG" }.Select(Environment.GetEnvironmentVariable)
                .FirstOrDefault(value => !string.IsNullOrEmpty(value));
            bool validateUtf8 = OperatingSystem.IsMacOS() && locale != null &&
                locale.Replace("-", "").Contains("UTF8", StringComparison.OrdinalIgnoreCase);
            while (!remaining.IsEmpty)
            {
                int end = remaining.IndexOf((byte)'\n');
                int length = end < 0 ? remaining.Length : end + 1;
                var line = remaining[..length];
                if (validateUtf8)
                    StrictUtf8.GetCharCount(line);
                WriteLine(output, line, replacement);
                remaining = remaining[length..];
            }
            return 0;
        }
        catch (DecoderFallbackException)
        {
            error.WriteLine("sed: RE error: illegal byte sequence");
            return 16;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(exception.Message);
            return 16;
        }
    }

    private static void WriteLine(Stream output, ReadOnlySpan<byte> line, ReadOnlySpan<byte> flight)
    {
        ReadOnlySpan<byte> marker = "__FLIGHT__"u8;
        int offset;
        while ((offset = line.IndexOf(marker)) >= 0)
        {
            output.Write(line[..offset]);
            output.Write(flight);
            line = line[(offset + marker.Length)..];
        }
        output.Write(line);
    }
}
