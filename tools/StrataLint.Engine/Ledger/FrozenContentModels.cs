using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StrataLint.Engine;

internal static class FrozenHashDomains
{
    internal const string Statement = "trureturing:statement:v1\0";
}

internal static class FrozenContentHash
{
    internal static string Compute(string domain, ReadOnlySpan<byte> material)
    {
        using var hash = Start(domain);
        hash.AppendData(material);
        return Finish(hash);
    }

    internal static IncrementalHash Start(string domain)
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(domain));
        return hash;
    }

    internal static string Finish(IncrementalHash hash) =>
        "sha256:" + Convert.ToHexStringLower(hash.GetHashAndReset());
}

internal static partial class FrozenHashSyntax
{
    [GeneratedRegex("^sha256:[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();

    internal static bool IsSha256(string value) => Sha256Pattern().IsMatch(value);
}

public sealed record StatementId
{
    private StatementId(string value) => Value = value;

    public string Value { get; }

    internal static StatementId Create(string value) => new(value);

    public override string ToString() => Value;
}

public sealed record FrozenDeclarationStatement(
    string DeclarationNameKey,
    string Kind,
    StatementId StatementId);
