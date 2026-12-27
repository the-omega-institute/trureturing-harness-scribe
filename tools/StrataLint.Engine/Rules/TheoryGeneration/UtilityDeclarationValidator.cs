namespace StrataLint.Engine;

internal static class UtilityDeclarationValidator
{
    internal static IEnumerable<Gid> DeclarationReferences(UtilityDeclaration declaration)
    {
        if (declaration.BasisTarget?.Gid is { } basis)
        {
            yield return basis;
        }

        if (declaration.Instance is { } instance)
        {
            yield return instance;
        }

        foreach (var premise in declaration.Premises)
        {
            yield return premise;
        }

        if (declaration.Result is { } result)
        {
            yield return result;
        }

        if (declaration.Claim is { } claim)
        {
            yield return claim;
        }
    }
}
