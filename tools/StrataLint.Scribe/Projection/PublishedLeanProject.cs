using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class PublishedLeanProject
{
    internal const string ManifestPath = "Meta/ReportProducers/lean-managed-project.json";
    internal const string ProfilePath = ".config/mise/conf.d/compiled-judge-runtime.toml";
    internal const string SourcesManifest = "Meta/ReportProducers/lean-compiled-sources.json";
    internal const string EngineSourcesManifest = "Meta/ReportProducers/engine-compiled-sources.json";
    internal const string TruthSourcesManifest = "Meta/ReportProducers/truth-compiled-sources.json";
    internal const string EngineBuildManifest = "Meta/ReportProducers/engine-build-inputs.json";
    internal const string TruthBuildManifest = "Meta/ReportProducers/truth-build-inputs.json";
    internal const string LeanLockManifest = "Meta/ReportProducers/lean-build-lock.json";
    internal const string AnalyzerManifest = "Meta/ReportProducers/managed-analyzer-inputs.json";
    internal const string ReportShellManifest = "Meta/ReportProducers/report-shell-inputs.json";
    internal const string ReportWorkspaceProfile = "Meta/frozen-workspace/mise.toml";
    internal const string ReportWorkspaceEnvironment = "TRURETURING_SCRIBE_REPORT_WORKSPACE";
    internal const string InspectorModulesManifest = "Meta/ReportProducers/inspector-planning-sources.json";
    internal const string EngineeringInventoryManifest = "Meta/ReportProducers/engineering-project-inventory.json";
    internal const string InspectorManifest = "Meta/ReportProducers/inspector-report-inputs.json";
    internal const string SourcesPattern = "tools/StrataLint.Lean/**/*.cs";
    internal const string ProjectPath = "tools/StrataLint.Lean/StrataLint.Lean.csproj";
    internal const string SelectorManifest = "Meta/ReportProducers/lean-report-selector.json";
    internal const string ReportSelector = "tools/scripts/report/lean-report-selection.py";
    internal const string EnvironmentKey = "TRURETURING_LEAN_MANAGED_RUNTIME";

    private sealed record Binding(string Schema, string ProvenanceSha256, Dictionary<string, string> AssemblySha256);
    private sealed record SelectorBinding(string Schema, string Sha256);
    internal sealed record Inputs(IReadOnlySet<string> Literals, IReadOnlyDictionary<string, IReadOnlySet<string>> Sources,
        RepositorySnapshot ModuleSources, IReadOnlySet<string>? InspectorModules, IReadOnlySet<string>? EngineeringProjectInventory);
    private sealed record SourceBinding(string Schema, string SourcesSha256, Dictionary<string, string> SymbolsSha256);
    private sealed record DependencyBinding(string Schema, string SourcesSha256, Dictionary<string, string> SymbolsSha256,
        Dictionary<string, string> AssemblySha256);
    private sealed record Dependency(string Manifest, string Schema, string Assembly)
    {
        internal string Project => Assembly[(Assembly.LastIndexOf('.') + 1)..];
    }
    private static readonly Dependency[] Dependencies =
    [
        new(EngineSourcesManifest, "engine-compiled-sources-v1", "StrataLint.Engine"),
        new(TruthSourcesManifest, "truth-compiled-sources-v1", "Trureturing.Truth"),
    ];
    private static readonly Dependency[] BuildProjects =
    [
        new(LeanLockManifest, "lean-build-lock-v1", "StrataLint.Lean"),
        new(EngineBuildManifest, "engine-build-inputs-v1", "StrataLint.Engine"),
        new(TruthBuildManifest, "truth-build-inputs-v1", "Trureturing.Truth"),
    ];
    private static readonly string[] AnalyzerInputs =
    [
        "tools/Architecture/BannedSymbols.txt",
        "tools/Architecture/BannedSymbols.Determinism.txt",
        "tools/Architecture/BannedSymbols.Guid.txt",
    ];
    private sealed record ReportShellBinding(string Schema, string ProvenanceSha256, string FilesSha256, string[]? AdditionalScripts = null);
    private sealed record InspectorBinding(string Schema, string ManifestSha256, string FilesSha256);
    private sealed record EngineeringInventoryBinding(string Schema, string ManifestSha256);
    private sealed record AnalyzerBinding(string Schema, Dictionary<string, string> Files);
    private sealed record BuildInputs(string Schema, string LockSha256, string? ProjectSha256 = null);
    private sealed record Provenance(string Source, string Revision, string ManagedProject, string DotnetSdk);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
    };

    internal delegate (int ExitCode, byte[] StandardOutput, byte[] StandardError)? RunVerifier(string operation, byte[] request);

    internal static Inputs? Read(RepositorySnapshot snapshot, string? runtime) =>
        Read(snapshot, runtime, RetiredToolsInventory.VerifyIdentity);

    internal static Inputs? Read(RepositorySnapshot snapshot, string? runtime, RunVerifier run)
    {
        // Null and empty both fail each field's contract. Framing also preserves
        // embedded NULs and long SDK names that cannot travel in arguments.
        void RequireIdentity(string operation, string rejection, params string?[] fields)
        {
            using var request = new MemoryStream();
            using (var writer = new BinaryWriter(request, Encoding.UTF8, leaveOpen: true))
            {
                foreach (var field in fields)
                {
                    var bytes = Encoding.UTF8.GetBytes(field ?? "");
                    writer.Write(bytes.Length);
                    writer.Write(bytes);
                }
            }
            var result = run(operation, request.ToArray());
            if (result is not { StandardOutput.Length: 0, StandardError.Length: 0, ExitCode: 0 or 1 })
                throw new InvalidDataException($"{ManifestPath}: Lean project identity verifier unavailable or failed");
            if (result.Value.ExitCode == 1)
                throw new InvalidDataException($"{ManifestPath}: {rejection}");
        }

        var hasSources = snapshot.TryGetFile(SourcesManifest, out var sourceEntry);
        var dependencies = Dependencies.Where(project => snapshot.TryGetFile(project.Manifest, out _)).ToArray();
        var builds = BuildProjects.Where(project => snapshot.TryGetFile(project.Manifest, out _)).ToArray();
        var hasAnalyzers = snapshot.TryGetFile(AnalyzerManifest, out var analyzerEntry);
        var hasShells = snapshot.TryGetFile(ReportShellManifest, out var shellEntry);
        var hasModules = snapshot.TryGetFile(InspectorModulesManifest, out var moduleEntry);
        var hasEngineeringInventory = snapshot.TryGetFile(EngineeringInventoryManifest, out var engineeringEntry);
        var hasInspector = snapshot.TryGetFile(InspectorManifest, out var inspectorEntry);
        var hasSelector = snapshot.TryGetFile(SelectorManifest, out var selectorEntry);
        if (!snapshot.TryGetFile(ManifestPath, out var declaration))
        {
            if (hasSources) throw new InvalidDataException($"{SourcesManifest}: missing runtime registration {ManifestPath}");
            if (dependencies.Length != 0) throw new InvalidDataException($"{dependencies[0].Manifest}: missing runtime registration {ManifestPath}");
            if (builds.Length != 0) throw new InvalidDataException($"{builds[0].Manifest}: missing runtime registration {ManifestPath}");
            if (hasAnalyzers) throw new InvalidDataException($"{AnalyzerManifest}: missing runtime registration {ManifestPath}");
            if (hasShells) throw new InvalidDataException($"{ReportShellManifest}: missing runtime registration {ManifestPath}");
            if (hasModules) throw new InvalidDataException($"{InspectorModulesManifest}: missing runtime registration {ManifestPath}");
            if (hasEngineeringInventory) throw new InvalidDataException($"{EngineeringInventoryManifest}: missing runtime registration {ManifestPath}");
            if (hasInspector) throw new InvalidDataException($"{InspectorManifest}: missing runtime registration {ManifestPath}");
            if (hasSelector) throw new InvalidDataException($"{SelectorManifest}: missing runtime registration {ManifestPath}");
            return null;
        }
        if (string.IsNullOrEmpty(runtime))
        {
            if (!hasSources && !hasShells && !hasModules && !hasEngineeringInventory && !hasInspector && !hasAnalyzers && builds.Length == 0 && dependencies.Length == 0 && snapshot.TryGetFile(ProjectPath, out _) && (!hasSelector || snapshot.TryGetFile(ReportSelector, out _)))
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
            RequireIdentity("lean-digest", "Lean project provenance checksum does not match",
                binding.ProvenanceSha256, Convert.ToHexStringLower(SHA256.HashData(record)));
            var origin = JsonSerializer.Deserialize<Provenance>(record, Options);
            RequireIdentity("lean-origin", "published runtime does not identify the required Lean project",
                origin?.ManagedProject, origin?.DotnetSdk, origin?.Source, origin?.Revision);
            using var binary = File.OpenRead(Path.Combine(runtime, "managed", "StrataLint.Lean.dll"));
            using var lean = VerifyAssembly(binary, "StrataLint.Lean", "Lean", expected, ManifestPath, platform);
            var inputs = new HashSet<string>(StringComparer.Ordinal) { ProjectPath };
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
            var sources = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            if (hasSources)
            {
                var sourceBinding = JsonSerializer.Deserialize<SourceBinding>(sourceEntry!.Text, Options);
                if (sourceBinding?.Schema != "lean-compiled-sources-v1" || sourceBinding.SymbolsSha256 is null
                    || !sourceBinding.SymbolsSha256.TryGetValue(platform, out var symbolsDigest))
                    throw new InvalidDataException($"{SourcesManifest}: invalid Lean compiler source registration");
                sources.Add(SourcesPattern, ReadDocuments(lean, runtime, "StrataLint.Lean", "Lean", symbolsDigest, sourceBinding.SourcesSha256, SourcesManifest));
                inputs.Add(SourcesManifest);
            }
            foreach (var project in dependencies)
            {
                var declarationText = snapshot.Files[RepoPath.CreateKnown(project.Manifest)].Text;
                var source = JsonSerializer.Deserialize<DependencyBinding>(declarationText, Options);
                if (source?.Schema != project.Schema || source.SymbolsSha256 is null || source.AssemblySha256 is null
                    || !source.SymbolsSha256.TryGetValue(platform, out var symbols) || !source.AssemblySha256.TryGetValue(platform, out var digest))
                    throw new InvalidDataException($"{project.Manifest}: invalid {project.Project} compiler source registration");
                using var dependency = File.OpenRead(Path.Combine(runtime, "managed", project.Assembly + ".dll"));
                using var pe = VerifyAssembly(dependency, project.Assembly, project.Project, digest, project.Manifest, platform);
                sources.Add($"tools/{project.Assembly}/**/*.cs",
                    ReadDocuments(pe, runtime, project.Assembly, project.Project, symbols, source.SourcesSha256, project.Manifest));
                inputs.Add(project.Manifest);
            }
            foreach (var project in builds)
            {
                var declarationText = snapshot.Files[RepoPath.CreateKnown(project.Manifest)].Text;
                var build = JsonSerializer.Deserialize<BuildInputs>(declarationText, Options);
                if (build?.Schema != project.Schema || (build.ProjectSha256 is null) != (project.Manifest == LeanLockManifest))
                    throw new InvalidDataException($"{project.Manifest}: invalid {project.Project} build registration");
                var root = $"tools/{project.Assembly}/";
                if (build.ProjectSha256 is { } projectHash)
                    inputs.Add(VerifyBuildInput(runtime, root + project.Assembly + ".csproj", projectHash, project.Manifest, project.Project));
                inputs.Add(VerifyBuildInput(runtime, root + "packages.lock.json", build.LockSha256, project.Manifest, project.Project));
                inputs.Add(project.Manifest);
            }
            if (hasAnalyzers)
            {
                inputs.UnionWith(ReadAnalyzerInputs(runtime, analyzerEntry!.Text));
                inputs.Add(AnalyzerManifest);
            }
            var moduleSources = snapshot;
            if (hasInspector)
            {
                moduleSources = ReadInspectorFiles(snapshot, runtime, inspectorEntry!.Text, inputs);
                inputs.Add(InspectorManifest);
            }
            if (hasShells)
            {
                inputs.UnionWith(ReadReportShellFiles(snapshot, Environment.GetEnvironmentVariable(ReportWorkspaceEnvironment), shellEntry!.Text));
                inputs.Add(ReportWorkspaceProfile);
                inputs.Add(ReportShellManifest);
            }
            IReadOnlySet<string>? modules = null;
            if (hasModules)
            {
                (moduleSources, modules) = ReadInspectorModules(moduleSources, runtime, moduleEntry!.Text);
                inputs.Add(InspectorModulesManifest);
            }
            IReadOnlySet<string>? projects = null;
            if (hasEngineeringInventory)
            {
                projects = ReadEngineeringInventory(runtime, engineeringEntry!.Text);
                inputs.Add(EngineeringInventoryManifest);
            }
            return new(inputs, sources, moduleSources, modules, projects);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            throw new InvalidDataException($"{ManifestPath}: cannot read the installed Lean project: {error.Message}", error);
        }
    }

    internal static IReadOnlySet<string> ReadEngineeringInventory(string runtime, string declaration)
    {
        var binding = JsonSerializer.Deserialize<EngineeringInventoryBinding>(declaration, Options);
        if (binding?.Schema != "engineering-project-inventory-v1")
            throw new InvalidDataException($"{EngineeringInventoryManifest}: invalid engineering project inventory registration");
        var manifest = File.ReadAllBytes(Path.Combine(runtime, "engineering-project-files.txt"));
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != binding.ManifestSha256)
        {
            var historical = Path.Combine(runtime, "historical-engineering-project-files.txt");
            if (!File.Exists(historical))
                throw new InvalidDataException($"{EngineeringInventoryManifest}: engineering project inventory checksum does not match");
            manifest = File.ReadAllBytes(historical);
            if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != binding.ManifestSha256)
                throw new InvalidDataException($"{EngineeringInventoryManifest}: engineering project inventory checksum does not match");
        }

        var lines = Encoding.UTF8.GetString(manifest).Split('\n');
        if (lines.Length < 2 || lines[^1].Length != 0)
            throw new InvalidDataException($"{EngineeringInventoryManifest}: expected newline-terminated engineering project identities");
        var projects = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (var line in lines[..^1])
        {
            var fields = line.Split('\t');
            if (fields is not [var mode, var hash, var path] || mode is not ("100644" or "100755")
                || hash.Length != 64 || !hash.All(char.IsAsciiHexDigitLower)
                || !path.StartsWith("tools/", StringComparison.Ordinal) || !path.EndsWith(".csproj", StringComparison.Ordinal)
                || !RepoPath.TryCreate(path, out _) || StringComparer.Ordinal.Compare(previous, path) >= 0)
                throw new InvalidDataException($"{EngineeringInventoryManifest}: invalid engineering project identity");
            projects.Add(path);
            previous = path;
        }
        return projects;
    }

    internal static RepositorySnapshot ReadInspectorFiles(RepositorySnapshot snapshot, string runtime, string declaration, HashSet<string> inputs)
    {
        var binding = JsonSerializer.Deserialize<InspectorBinding>(declaration, Options);
        if (binding?.Schema != "inspector-report-inputs-v1")
            throw new InvalidDataException($"{InspectorManifest}: invalid inspector report registration");
        var manifest = File.ReadAllBytes(Path.Combine(runtime, "runtime-files.txt"));
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != binding.ManifestSha256)
            throw new InvalidDataException($"{InspectorManifest}: runtime file manifest checksum does not match");
        var members = Encoding.UTF8.GetString(manifest).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        var files = ReportProducerScope.InspectorReportFiles(snapshot);
        foreach (var path in files)
            if (!members.Contains(path)) throw new InvalidDataException($"{InspectorManifest}: unpublished inspector input {path}");
        inputs.UnionWith(files);
        return ReadInspectorContents(snapshot, runtime, files, binding.FilesSha256, InspectorManifest, "inspector report input");
    }

    internal static (RepositorySnapshot Snapshot, IReadOnlySet<string> Files) ReadInspectorModules(
        RepositorySnapshot snapshot, string runtime, string declaration)
    {
        var binding = JsonSerializer.Deserialize<InspectorBinding>(declaration, Options);
        if (binding?.Schema != "inspector-planning-sources-v1")
            throw new InvalidDataException($"{InspectorModulesManifest}: invalid inspector planning registration");
        var manifest = File.ReadAllBytes(Path.Combine(runtime, "inspector-planning-files.txt"));
        if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != binding.ManifestSha256)
            throw new InvalidDataException($"{InspectorModulesManifest}: planning source manifest checksum does not match");
        var text = Encoding.UTF8.GetString(manifest);
        var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (paths.Length == 0 || text != string.Concat(paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(path => path + "\n")))
            throw new InvalidDataException($"{InspectorModulesManifest}: invalid planning source manifest");
        ReportProducerScope.ValidateInspectorModules(snapshot, paths);
        var effective = ReadInspectorContents(snapshot, runtime, paths, binding.FilesSha256, InspectorModulesManifest, "inspector module");
        return (effective, paths.ToHashSet(StringComparer.Ordinal));
    }

    private static RepositorySnapshot ReadInspectorContents(RepositorySnapshot snapshot, string runtime, string[] files,
        string expected, string registration, string label)
    {
        var missing = new List<RawRepositoryEntry>();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in files)
        {
            var installed = Path.Combine(runtime, path);
            var bytes = File.ReadAllBytes(installed);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (path.EndsWith(".lean", StringComparison.Ordinal) && !snapshot.TryGetFile(path, out _))
                missing.Add(new(path, [.. bytes]));
            if (OperatingSystem.IsWindows()) throw new InvalidDataException($"{registration}: unsupported runtime platform");
            var executable = (File.GetUnixFileMode(installed) & UnixFileMode.UserExecute) != 0;
            digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + (executable ? "100755" : "100644") + "\0" + hash + "\n"));
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != expected)
            throw new InvalidDataException($"{registration}: {label} checksum does not match");
        if (missing.Count == 0) return snapshot;
        return SnapshotDecoder.Decode(RawRepositorySnapshot.Create(missing)) switch
        {
            SnapshotDecodeOutcome.Decoded decoded =>
                RepositorySnapshot.Create(snapshot.Files.AddRange(decoded.Snapshot.Files), snapshot.PathInventory),
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
    }

    internal static string[] ReadReportShellFiles(RepositorySnapshot snapshot, string? workspace, string declaration)
    {
        var binding = JsonSerializer.Deserialize<ReportShellBinding>(declaration, Options);
        if (binding is not { Schema: "report-shell-inputs-v1", AdditionalScripts: null }
            and not { Schema: "report-shell-inputs-v2", AdditionalScripts.Length: > 0 })
            throw new InvalidDataException($"{ReportShellManifest}: invalid report shell registration");
        if (!snapshot.TryGetFile(ReportWorkspaceProfile, out _) || string.IsNullOrEmpty(workspace))
            throw new InvalidDataException($"{ReportShellManifest}: missing installed report workspace or {ReportWorkspaceProfile}");
        var provenance = File.ReadAllBytes(Path.Combine(workspace, "provenance.json"));
        if (Convert.ToHexStringLower(SHA256.HashData(provenance)) != binding.ProvenanceSha256)
            throw new InvalidDataException($"{ReportShellManifest}: report workspace provenance checksum does not match");
        var files = ReportProducerScope.ReportShellFiles(snapshot, binding.AdditionalScripts ?? []);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in files)
        {
            var installed = Path.Combine(workspace, path);
            using var entry = File.OpenRead(installed);
            if (OperatingSystem.IsWindows()) throw new InvalidDataException($"{ReportShellManifest}: unsupported runtime platform");
            var executable = (File.GetUnixFileMode(installed) & UnixFileMode.UserExecute) != 0;
            var hash = Convert.ToHexStringLower(SHA256.HashData(entry));
            digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + (executable ? "100755" : "100644") + "\0" + hash + "\n"));
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != binding.FilesSha256)
            throw new InvalidDataException($"{ReportShellManifest}: report shell input checksum does not match");
        return files;
    }

    private static IReadOnlyDictionary<string, string> AnalyzerDigests(string declaration)
    {
        var binding = JsonSerializer.Deserialize<AnalyzerBinding>(declaration, Options);
        if (binding?.Schema != "managed-analyzer-inputs-v1" || binding.Files?.Count != AnalyzerInputs.Length)
            throw new InvalidDataException($"{AnalyzerManifest}: invalid analyzer input registration");
        foreach (var path in AnalyzerInputs)
            if (!binding.Files.ContainsKey(path))
                throw new InvalidDataException($"{AnalyzerManifest}: missing analyzer registration for {path}");
        return binding.Files;
    }

    private static IEnumerable<string> ReadAnalyzerInputs(string runtime, string declaration)
    {
        var digests = AnalyzerDigests(declaration);
        return AnalyzerInputs.Select(path => VerifyBuildInput(runtime, path, digests[path], AnalyzerManifest, "analyzer"));
    }

    internal static string[] ResolveMissingSdkRules(string root, string[] hostPaths, string bundledDirectory)
    {
        var manifest = Path.Combine(root, AnalyzerManifest);
        if (!File.Exists(manifest) || hostPaths.All(File.Exists)) return hostPaths;
        var digests = AnalyzerDigests(File.ReadAllText(manifest));
        return hostPaths.Select(hostPath =>
        {
            if (File.Exists(hostPath)) return hostPath;
            var path = Path.GetRelativePath(root, hostPath).Replace(Path.DirectorySeparatorChar, '/');
            var bundled = Path.Combine(bundledDirectory, Path.GetFileName(hostPath));
            using var file = File.OpenRead(bundled);
            if (!digests.TryGetValue(path, out var expected) || Convert.ToHexStringLower(SHA256.HashData(file)) != expected)
                throw new InvalidDataException($"{AnalyzerManifest}: installed Scribe SDK rule checksum does not match {path}");
            return bundled;
        }).ToArray();
    }

    private static string VerifyBuildInput(string runtime, string path, string expected, string manifest, string owner)
    {
        using var file = File.OpenRead(Path.Combine(runtime, "build-inputs", path));
        if (Convert.ToHexStringLower(SHA256.HashData(file)) != expected)
            throw new InvalidDataException($"{manifest}: installed {owner} build input checksum does not match {path}");
        return path;
    }

    private static PEReader VerifyAssembly(Stream assembly, string assemblyName, string project, string digest, string manifest, string platform)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(assembly)) != digest)
            throw new InvalidDataException($"{manifest}: {project} managed assembly does not match {platform}");
        assembly.Position = 0;
        var reader = new PEReader(assembly, PEStreamOptions.LeaveOpen);
        try
        {
            var metadata = reader.GetMetadataReader();
            if (!metadata.IsAssembly || metadata.GetString(metadata.GetAssemblyDefinition().Name) != assemblyName)
                throw new InvalidDataException($"{manifest}: {project} managed assembly does not match {platform}");
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private static IReadOnlySet<string> ReadDocuments(PEReader assembly, string runtime, string assemblyName, string project, string symbolsDigest,
        string sourcesDigest, string manifest)
    {
        using var stream = File.OpenRead(Path.Combine(runtime, "managed", assemblyName + ".pdb"));
        if (Convert.ToHexStringLower(SHA256.HashData(stream)) != symbolsDigest)
            throw new InvalidDataException($"{manifest}: {project} portable PDB checksum does not match");
        stream.Position = 0;
        using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
        var metadata = provider.GetMetadataReader();
        var id = new BlobContentId(metadata.DebugMetadataHeader!.Id);
        var entries = assembly.ReadDebugDirectory().Where(entry => entry.Type == DebugDirectoryEntryType.CodeView).ToArray();
        if (entries.Length != 1 || entries[0].Stamp != id.Stamp || assembly.ReadCodeViewDebugDirectoryData(entries[0]).Guid != id.Guid)
            throw new InvalidDataException($"{manifest}: portable PDB does not belong to the installed {project} assembly");
        return CompiledProjectDocuments.Read(metadata, "/trureturing-tools/", $"tools/{assemblyName}/",
            sourcesDigest, manifest, project).ToHashSet(StringComparer.Ordinal);
    }
}
