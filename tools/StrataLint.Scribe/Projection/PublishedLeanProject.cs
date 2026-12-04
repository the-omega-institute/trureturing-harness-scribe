using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class PublishedLeanProject
{
    internal const string ManifestPath = "Meta/ReportProducers/lean-managed-project.json";
    internal const string ProfilePath = ".config/mise/conf.d/compiled-judge-runtime.toml";
    internal const string ProjectPath = "tools/StrataLint.Lean/StrataLint.Lean.csproj";
    internal const string SelectorManifest = "Meta/ReportProducers/lean-report-selector.json";
    internal const string ReportSelector = "tools/scripts/report/lean-report-selection.py";
    internal const string EnvironmentKey = "TRURETURING_LEAN_MANAGED_RUNTIME";

    private sealed record Binding(string Schema, string ProvenanceSha256, Dictionary<string, string> AssemblySha256);
    private sealed record SelectorBinding(string Schema, string Sha256);
    private sealed record Provenance(string Source, string Revision, string ManagedProject, string DotnetSdk);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
    };

    internal static IReadOnlySet<string>? Read(RepositorySnapshot snapshot, string? runtime)
    {
        var hasSelector = snapshot.TryGetFile(SelectorManifest, out var selectorEntry);
        if (!snapshot.TryGetFile(ManifestPath, out var declaration))
        {
            if (hasSelector) throw new InvalidDataException($"{SelectorManifest}: missing runtime registration {ManifestPath}");
            return null;
        }
        if (string.IsNullOrEmpty(runtime))
        {
            if (snapshot.TryGetFile(ProjectPath, out _) && (!hasSelector || snapshot.TryGetFile(ReportSelector, out _)))
                return null;
            throw new InvalidDataException($"{ManifestPath}: missing installed Lean managed runtime");
        }
        try
        {
            var binding = JsonSerializer.Deserialize<Binding>(declaration.Text, Options);
            if (binding?.Schema != "lean-managed-project-v1" || binding.AssemblySha256 is null)
                throw new InvalidDataException($"{ManifestPath}: invalid Lean managed project binding");
            var os = OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "unsupported";
            var platform = $"{os}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
            if (!binding.AssemblySha256.TryGetValue(platform, out var expected))
                throw new InvalidDataException($"{ManifestPath}: no managed assembly checksum for {platform}");
            var record = File.ReadAllBytes(Path.Combine(runtime, "provenance.json"));
            if (Convert.ToHexStringLower(SHA256.HashData(record)) != binding.ProvenanceSha256)
                throw new InvalidDataException($"{ManifestPath}: Lean project provenance checksum does not match");
            var origin = JsonSerializer.Deserialize<Provenance>(record, Options);
            if (origin?.ManagedProject != ProjectPath || string.IsNullOrWhiteSpace(origin.DotnetSdk)
                || origin.Source != "https://github.com/the-omega-institute/trureturing-tools.git"
                || origin.Revision is not { Length: 40 } || !origin.Revision.All(char.IsAsciiHexDigitLower))
                throw new InvalidDataException($"{ManifestPath}: published runtime does not identify the required Lean project");
            var binary = Path.Combine(runtime, "managed", "StrataLint.Lean.dll");
            using var assembly = File.OpenRead(binary);
            if (Convert.ToHexStringLower(SHA256.HashData(assembly)) != expected
                || AssemblyName.GetAssemblyName(binary).Name != "StrataLint.Lean")
                throw new InvalidDataException($"{ManifestPath}: Lean managed assembly does not match {platform}");
            var inputs = new HashSet<string>(StringComparer.Ordinal) { origin.ManagedProject };
            if (hasSelector)
            {
                var selectorBinding = JsonSerializer.Deserialize<SelectorBinding>(selectorEntry!.Text, Options);
                if (selectorBinding?.Schema != "lean-report-selector-v1")
                    throw new InvalidDataException($"{SelectorManifest}: invalid Lean report selector registration");
                using var selector = File.OpenRead(Path.Combine(runtime, ReportSelector));
                if (Convert.ToHexStringLower(SHA256.HashData(selector)) != selectorBinding.Sha256)
                    throw new InvalidDataException($"{SelectorManifest}: installed report selector checksum does not match");
                inputs.Add(ReportSelector);
                inputs.Add(SelectorManifest);
            }
            return inputs;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            throw new InvalidDataException($"{ManifestPath}: cannot read the installed Lean project: {error.Message}", error);
        }
    }
}
