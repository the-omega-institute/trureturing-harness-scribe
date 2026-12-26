using System;
using System.Security.Cryptography;

namespace Trureturing.Truth;

public static class Sha256Sums
{
    /// <summary>Lowercase-hex SHA-256 of <paramref name="content"/>.</summary>
    public static string HashHex(ReadOnlySpan<byte> content)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(content, hash);
        return Convert.ToHexStringLower(hash);
    }
}
