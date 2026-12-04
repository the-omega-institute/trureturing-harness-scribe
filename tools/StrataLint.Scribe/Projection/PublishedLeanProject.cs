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
    internal const string EnvironmentKey = "TRURETURING_LEAN_MANAGED_RUNTIME";

    private sealed record Binding(string Schema, string ProvenanceSha256, Dictionary<string, string> AssemblySha256);
    private sealed record Provenance(string Source, string Revision, string ManagedProject, string DotnetSdk);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
    };

    internal static string? Read(RepositorySnapshot snapshot, string? runtime)
    {
        if (!snapshot.TryGetFile(ManifestPath, out var declaration)) return null;
        if (string.IsNullOrEmpty(runtime))
        {
            if (snapshot.TryGetFile(ProjectPath, out _)) return null;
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
            return origin.ManagedProject;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            throw new InvalidDataException($"{ManifestPath}: cannot read the installed Lean project: {error.Message}", error);
        }
    }
}
