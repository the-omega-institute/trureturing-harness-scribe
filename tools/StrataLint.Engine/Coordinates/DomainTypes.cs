using StrataLint.Engineering;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace StrataLint.Engine;

public enum Plane
{
    Formal,
    Blueprint,
    Evidence,
    Chronicle,
    Library,
    Papers,
}

public enum Generality
{
    General,
    Instance,
    Extremal,
}

public sealed record RepoPath
{
    private RepoPath(string value) => Value = value;

    public string Value { get; }

    public static bool TryCreate(string? value, [NotNullWhen(true)] out RepoPath? path)
    {
        if (RepositoryPathSyntax.IsValid(value))
        {
            path = new RepoPath(value!);
            return true;
        }

        path = null;
        return false;
    }

    public override string ToString() => Value;

    internal static RepoPath CreateKnown(string value) =>
        TryCreate(value, out var path)
            ? path
            : throw new ArgumentException("Invalid repository path.", nameof(value));
}

public sealed record ArtifactKindId
{
    private ArtifactKindId(string value) => Value = value;

    public string Value { get; }

    public static bool TryCreate(string? value, [NotNullWhen(true)] out ArtifactKindId? artifactKindId)
    {
        if (value is not null
            && Regex.IsMatch(value, "^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant))
        {
            artifactKindId = new ArtifactKindId(value);
            return true;
        }

        artifactKindId = null;
        return false;
    }

    public override string ToString() => Value;
}
