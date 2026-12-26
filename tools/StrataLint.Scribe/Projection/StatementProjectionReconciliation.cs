using StrataLint.Engine;

namespace StrataLint.Scribe;

public static class StatementProjectionReconciliation
{
    internal static bool IsAffectedBy(RepositorySnapshot snapshot, RawChangeSet? changes, PublishedLeanProject.Inputs? lean)
    {
        if (changes is null)
        {
            return true;
        }

        var implementation = ReportProducerScope.RegisteredInputs(snapshot, ProducerRegistration, changes,
            PublishedScribeInputs.ManifestPath, PublishedScribeInputs.Read(snapshot),
            lean?.Literals, PublishedLeanProject.ManifestPath, PublishedLeanProject.ProfilePath,
            lean?.Sources, lean?.InspectorModules, lean?.EngineeringProjectInventory);
        return RetiredToolsInventory.ProjectionRequired(changes.Paths, implementation);
    }

    private const string ProducerRegistration = "Meta/ReportProducers/scribe-content.json";
}
