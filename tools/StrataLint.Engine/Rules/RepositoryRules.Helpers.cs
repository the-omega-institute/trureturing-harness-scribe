using System.Text.RegularExpressions;

namespace StrataLint.Engine;

internal static partial class RepositoryRules
{
    internal static bool TryHeader(string text, out HeaderData header)
        => TryHeader(HeaderPattern.Match(text), out header);

    private static bool TryHeader(Match match, out HeaderData header)
    {
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups["digest"].Value))
        {
            header = HeaderData.Empty;
            return false;
        }

        header = new HeaderData(
            match.Groups["utility"].Success ? match.Groups["utility"].Value : null);
        return true;
    }

    internal sealed record HeaderData(string? Utility)
    {
        internal static HeaderData Empty { get; } = new(Utility: null);
    }
}
