using System.Collections.Immutable;

namespace StrataLint.Engine;

internal static partial class RepositoryRules
{
    internal const string AxiomDebtPath = "D5/X_Assumptions/AxiomDebt.lean";

    internal static ImmutableArray<RuleFinding> Axioms(LeanAxiomReport lean)
    {
        var registered = ImmutableHashSet<string>.Empty;
        if (RepoPath.TryCreate(AxiomDebtPath, out var debtRepoPath)
            && lean.Files.TryGetValue(debtRepoPath, out var debt))
        {
            registered = debt.Declarations
                .Where(static declaration => declaration.Kind == "axiom")
                .Select(static declaration => declaration.Name)
                .ToImmutableHashSet(StringComparer.Ordinal);
        }

        var findings = ImmutableArray.CreateBuilder<RuleFinding>();
        foreach (var (path, report) in lean.Files)
        {
            if (!string.IsNullOrEmpty(report.Error))
            {
                findings.Add(new RuleFinding(path.Value, $"Lean environment inspection failed: {report.Error}"));
                continue;
            }

            var direct = report.Declarations
                .Where(static declaration => declaration.Kind == "axiom")
                .Select(static declaration => declaration.Name)
                .ToImmutableHashSet(StringComparer.Ordinal);
            if (path.Value != AxiomDebtPath && direct.Count > 0)
            {
                findings.Add(new RuleFinding(
                    path.Value,
                    "axiom declarations are confined to AxiomDebt.lean: "
                    + string.Join(", ", direct.Order(StringComparer.Ordinal))));
            }

            var extra = report.Declarations
                .SelectMany(static declaration => declaration.Axioms)
                .Where(axiom => axiom != "sorryAx"
                    && !direct.Contains(axiom)
                    && !registered.Contains(axiom)
                    && !LeanAxiomFacts.IsStandard(axiom))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (extra.Length > 0)
            {
                findings.Add(new RuleFinding(
                    path.Value,
                    "unregistered transitive axiom closure: " + string.Join(", ", extra)));
            }
        }

        return findings.ToImmutable();
    }
}
