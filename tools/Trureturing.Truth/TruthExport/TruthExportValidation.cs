using System.Collections.Immutable;

namespace Trureturing.Truth;

public static class TruthExportValidation
{
    // Frozen declarations use the exact kind names emitted by the Lean inspector.
    public static readonly ImmutableHashSet<string> DeclarationKinds =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "axiom",
            "constructor",
            "def",
            "inductive",
            "opaque",
            "quotient",
            "recursor",
            "theorem");

    public static void RequireSha256Id(string value, string field)
    {
        const string prefix = "sha256:";
        if (value is null
            || value.Length != prefix.Length + 64
            || !value.StartsWith(prefix, StringComparison.Ordinal)
            || !IsLowerHex(value.AsSpan(prefix.Length)))
        {
            throw new FormatException(
                $"Truth export {field} must be exactly 'sha256:' followed by 64 lowercase hex characters.");
        }
    }

    public static void RequireKind(string value)
    {
        if (value is null || !DeclarationKinds.Contains(value))
        {
            throw new FormatException("Truth export declaration kind is unsupported.");
        }
    }

    private static bool IsLowerHex(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
