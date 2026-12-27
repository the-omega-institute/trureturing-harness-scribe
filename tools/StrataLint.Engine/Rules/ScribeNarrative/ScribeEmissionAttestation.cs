using System.Collections.Immutable;

namespace StrataLint.Engine;

internal sealed record ScribeEmissionRecord(
    string Gid,
    string DefinitionPath,
    string DefinitionSha256,
    string EmissionPath,
    string EmissionSha256);

internal sealed record ScribeDescribeLatexRecord(
    string NodeId,
    string DefinitionPath,
    string Kind,
    bool HasValidLatex,
    string FormulaProvenance,
    string? ProjectionFailureReason);

internal static class ScribeEmissionAttestation
{
    internal static void Validate(
        IEnumerable<ScribeEmissionRecord> values,
        IEnumerable<string> declarationReferences,
        IEnumerable<ScribeDescribeLatexRecord> describeLatexRecords)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(declarationReferences);
        ArgumentNullException.ThrowIfNull(describeLatexRecords);
        var records = values.ToArray();
        ValidateRecords(records);
        var references = declarationReferences.ToImmutableHashSet(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            if (!Gid.TryParse(reference, out var gid)
                || gid.ToTarget() is not Target.Formal { Declaration: not null })
            {
                throw new FormatException(
                    $"verified Scribe declaration reference is not canonical: {reference}");
            }
        }

        var latexRecords = describeLatexRecords
            .OrderBy(static item => item.NodeId, StringComparer.Ordinal)
            .ToImmutableArray();
        var duplicateNode = latexRecords
            .GroupBy(static item => item.NodeId, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicateNode is not null)
        {
            throw new FormatException($"duplicate Scribe Describe node {duplicateNode.Key}");
        }
        foreach (var record in latexRecords)
        {
            var separator = record.NodeId.IndexOf("#describe/", StringComparison.Ordinal);
            var documentGid = separator > 0 ? record.NodeId[..separator] : string.Empty;
            if (!Gid.TryParse(documentGid, out _)
                || separator + "#describe/".Length == record.NodeId.Length
                || record.DefinitionPath != ScribeEmissionAttestation.DefinitionPath(documentGid))
            {
                throw new FormatException(
                    $"invalid Scribe Describe LaTeX coverage record {record.NodeId}");
            }
            _ = ScribeDescribeContract.RequiresLatex(record.Kind);
        }
    }

    private static void ValidateRecords(IReadOnlyList<ScribeEmissionRecord> records)
    {
        var duplicate = records.GroupBy(static item => item.Gid, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new FormatException($"duplicate Scribe emission GID {duplicate.Key}");
        }

        foreach (var record in records)
        {
            if (!Gid.TryParse(record.Gid, out _))
            {
                throw new FormatException($"invalid Scribe emission GID {record.Gid}");
            }

            var expectedDefinition = DefinitionPath(record.Gid);
            var expectedEmission = EmissionPath(record.Gid);
            if (record.DefinitionPath != expectedDefinition || record.EmissionPath != expectedEmission)
            {
                throw new FormatException($"noncanonical Scribe paths for {record.Gid}");
            }

            if (!FrozenHashSyntax.IsSha256(record.DefinitionSha256)
                || !FrozenHashSyntax.IsSha256(record.EmissionSha256))
            {
                throw new FormatException($"noncanonical Scribe fingerprint for {record.Gid}");
            }
        }
    }

    internal static string DefinitionPath(string gid) => $"Blueprint/{gid}.scribe.cs";

    internal static string EmissionPath(string gid) => $"Blueprint/{gid}.md";
}
