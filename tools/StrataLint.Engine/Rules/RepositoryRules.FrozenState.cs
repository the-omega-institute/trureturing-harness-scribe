using System.Collections.Immutable;

namespace StrataLint.Engine;

internal static partial class RepositoryRules
{
    internal static ImmutableArray<RuleFinding> FrozenStates(RepositorySnapshot current, AcceptedLeanClosure lean,
        IEnumerable<RepositoryFile> files)
    {
        var findings = ImmutableArray.CreateBuilder<RuleFinding>();
        var affected = files.OrderBy(static file => file.Path.Value, StringComparer.Ordinal).ToImmutableArray();
        if (affected.IsEmpty)
        {
            return findings.ToImmutable();
        }

        var states = LeanTruthStates.Resolve(current, lean);
        foreach (var file in affected)
        {
            var displayPath = "frozen state " + file.Path.Value;
            if (!FrozenStatePath.TryToModulePath(file.Path.Value, out var modulePath))
            {
                findings.Add(new RuleFinding(
                    displayPath,
                    "path must encode exactly one canonical repository Lean module"));
                continue;
            }

            FrozenStateRecord record;
            try
            {
                record = FrozenStateRecordLoader.Load(file);
            }
            catch (FormatException exception)
            {
                findings.Add(new RuleFinding(
                    displayPath,
                    exception.InnerException?.Message ?? exception.Message));
                continue;
            }

            if (!current.Files.ContainsKey(modulePath))
            {
                findings.Add(new RuleFinding(
                    displayPath,
                    $"module {modulePath.Value} does not exist"));
                continue;
            }

            // Every pin still needs a canonical path, record and live module.
            // Only owners in the verified closure have candidate kernel facts.
            if (!lean.Report.Files.ContainsKey(modulePath)) continue;

            if (!states.TryGetValue(modulePath, out var state) || state is not TruthState.Closed)
            {
                findings.Add(new RuleFinding(
                    displayPath,
                    $"module {modulePath.Value} has TruthState={state}, expected Closed"));
                continue;
            }

            if (!lean.Report.Files.TryGetValue(modulePath, out var report))
            {
                findings.Add(new RuleFinding(
                    displayPath,
                    $"module {modulePath.Value} has no current Lean report"));
                continue;
            }

            if (!record.HasInventory(FrozenStateRecord.Project(report)))
                findings.Add(new RuleFinding(displayPath, $"selector {modulePath.Value} declaration list mismatch with current report"));

            try { record.ValidatePairedStatements(report); }
            catch (FormatException exception) { findings.Add(new RuleFinding(displayPath, exception.Message)); }

            var actual = FrozenContentAddress.ComputeModuleStatementId(modulePath, report);
            if (record.StatementId != actual)
            {
                findings.Add(new RuleFinding(
                    displayPath,
                    $"selector {modulePath.Value} pin mismatch: "
                    + $"stored={record.StatementId.Value} actual={actual.Value}"));
            }
        }

        return findings.ToImmutable();
    }
}
