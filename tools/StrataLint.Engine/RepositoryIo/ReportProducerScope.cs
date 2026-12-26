using StrataLint.Engineering;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StrataLint.Engine;

// The pointer names an authored scope in the sole native report input manifest.
// It carries project roots for existing consumers, never a second source inventory.
internal sealed record ReportProducerScope(string Schema, string Registration, string Scope, string[] Projects)
{
    internal const string InputManifest = "lean-report-inputs.json";
    internal const string EngineeringManifest = EngineeringProjectSchema.ManifestPath;
    private sealed record Include(string Pattern, bool Optional);
    private sealed record PathSet(Include[] Include, string[] Exclude);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
    };

    internal static ReportProducerScope Read(RepositorySnapshot snapshot, string path)
        => Read(snapshot, path, null);

    private static ReportProducerScope Read(RepositorySnapshot snapshot, string path, IReadOnlySet<string>? publishedProjects)
    {
        try
        {
            if (!snapshot.TryGetFile(path, out var file))
                throw new InvalidDataException($"missing producer registration: {path}");
            var producer = JsonSerializer.Deserialize<ReportProducerScope>(file.Text, Options);
            if (producer is null || producer.Schema != "report-producer-scope-v2" || producer.Projects is null
                || producer.Scope is not ("lean-report" or "scribe-content") || producer.Registration != InputManifest)
                throw new InvalidDataException($"invalid producer registration: {path}");
            var inputs = producer.Projects.Append(producer.Registration).ToArray();
            EngineeringProjectSchema.ValidateInputPaths(inputs, path);
            if (producer.Projects.Any(project => !project.EndsWith(".csproj", StringComparison.Ordinal)))
                throw new InvalidDataException($"invalid producer project registration: {path}");
            foreach (var input in inputs)
                if (!snapshot.TryGetFile(input, out _) && publishedProjects?.Contains(input) != true)
                    throw new InvalidDataException($"producer {path} references absent input: {input}");
            _ = ScopeElement(NativeManifest(snapshot), producer.Scope);
            return producer;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"invalid producer {path}: {exception.Message}", exception);
        }
    }

    internal static IReadOnlySet<string> RegisteredInputs(RepositorySnapshot snapshot, string path, RawChangeSet changes,
        string bindingPath, IReadOnlySet<string> publishedSources, IReadOnlySet<string>? installedLeanInputs,
        string leanBindingPath, string leanProfilePath, IReadOnlyDictionary<string, IReadOnlySet<string>>? compiledProjects,
        IReadOnlySet<string>? inspectorModules = null, IReadOnlySet<string>? engineeringProjectInventory = null)
    {
        var publishedProjects = publishedSources.Where(source => source.EndsWith(".csproj", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        if (installedLeanInputs is not null)
            publishedProjects.UnionWith(installedLeanInputs.Where(input => input.EndsWith(".csproj", StringComparison.Ordinal)));
        var producer = Read(snapshot, path, publishedProjects);
        try
        {
            var manifest = NativeManifest(snapshot);
            var leanScope = ScopeElement(manifest, "lean-report");
            var selections = new List<(JsonElement Element, bool Published, IReadOnlySet<string>? Modules)> { (leanScope, false, null) };
            if (producer.Scope == "scribe-content") selections.Add((ScopeElement(manifest, producer.Scope), true, null));
            if (!manifest.TryGetProperty("inspector_sources", out var inspector))
                throw new InvalidDataException($"{InputManifest}: missing inspector_sources");
            selections.Add((inspector, false, inspectorModules));
            var current = snapshot.Files.Keys.Select(file => file.Value).ToArray();
            var scribeInputs = current.Concat(publishedSources).Distinct(StringComparer.Ordinal).ToArray();
            var compiledSources = compiledProjects?.Values.SelectMany(project => project) ?? Enumerable.Empty<string>();
            var available = scribeInputs.Concat(publishedProjects).Concat(compiledSources).Distinct(StringComparer.Ordinal).ToArray();
            var possible = current.Concat(changes.Paths.Select(file => file.Value)).Distinct(StringComparer.Ordinal).ToArray();
            var inputs = new HashSet<string>(StringComparer.Ordinal) { path, InputManifest, EngineeringManifest };
            var bindingRequired = false;
            foreach (var (selection, published, modules) in selections)
            {
                var set = selection.Deserialize<PathSet>(Options);
                if (set?.Include is null || set.Exclude is null)
                    throw new InvalidDataException($"{InputManifest}: invalid producer path set");
                var exclude = set.Exclude.Select(FileMapGlob.Create).ToArray();
                var lean = selection.Equals(leanScope) ? installedLeanInputs : null;
                if (lean is not null)
                {
                    foreach (var required in lean.Prepend(leanProfilePath).Prepend(leanBindingPath))
                        if (!set.Include.Any(include => include is { Optional: false } && include.Pattern == required)
                            || exclude.Any(glob => glob.IsMatch(required)))
                            throw new InvalidDataException($"{InputManifest}: Lean project requires literal input {required}");
                }
                var compiled = lean is null ? null : compiledProjects;
                if (compiled is not null)
                {
                    foreach (var (pattern, sources) in compiled)
                        if (!set.Include.Any(include => include is { Optional: false } && include.Pattern == pattern)
                            || sources.Any(source => exclude.Any(glob => glob.IsMatch(source))))
                            throw new InvalidDataException($"{InputManifest}: compiled runtime sources require the complete {pattern} registration");
                }
                var material = published ? scribeInputs : current;
                var candidates = possible;
                if (modules is not null)
                {
                    material = [.. material, .. modules];
                    candidates = [.. possible, .. modules];
                }
                foreach (var include in set.Include)
                {
                    if (include is null) throw new InvalidDataException($"{InputManifest}: invalid producer include");
                    var glob = FileMapGlob.Create(include.Pattern);
                    bool Matches(string source) => glob.IsMatch(source) && !exclude.Any(item => item.IsMatch(source));
                    if (published && include.Pattern == bindingPath && !include.Optional && Matches(bindingPath))
                        bindingRequired = true;
                    if (!include.Optional && !material.Any(Matches)
                        && lean?.Contains(include.Pattern) != true && compiled?.ContainsKey(include.Pattern) != true)
                        throw new InvalidDataException($"{InputManifest}: required registration has no files after exclusions: {include.Pattern}");
                    inputs.UnionWith(candidates.Where(Matches));
                }
            }
            if (publishedSources.Count != 0 && !bindingRequired)
                throw new InvalidDataException($"{bindingPath}: published source binding must be a required literal input of {producer.Scope}");
            inputs.UnionWith(publishedSources);
            if (installedLeanInputs is not null) inputs.UnionWith(installedLeanInputs);
            inputs.UnionWith(compiledSources);
            // All project paths establish catalog coverage. Only the producer's declared reference closure selects changes.
            var catalogPaths = publishedSources.Concat(publishedProjects).Concat(engineeringProjectInventory ?? Enumerable.Empty<string>());
            var registry = EngineeringProjectRegistry.Read(snapshot, catalogPaths);
            inputs.UnionWith(registry.ProjectInputs(producer.Projects, available, changes.Paths.Select(file => file.Value)));
            return inputs;
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new InvalidDataException($"invalid producer {path}: {exception.Message}", exception);
        }
    }

    internal static void ValidateInspectorModules(RepositorySnapshot snapshot, string[] paths)
    {
        const string inspector = "tools/lean-inspector/**/*.lean";
        const string inspectorInterface = "tools/lean-inspector-interface/**/*.lean";
        if (!NativeManifest(snapshot).TryGetProperty("inspector_sources", out var scope))
            throw new InvalidDataException($"{InputManifest}: missing inspector_sources");
        var set = scope.Deserialize<PathSet>(Options);
        if (set?.Include is null || set.Exclude is null || set.Include.Any(include => include is null))
            throw new InvalidDataException($"{InputManifest}: invalid inspector source scope");
        foreach (var (pattern, optional) in new[] { (inspector, true), (inspectorInterface, false) })
            if (set.Include.Where(include => include.Pattern == pattern).ToArray() is not [var entry] || entry.Optional != optional)
                throw new InvalidDataException($"{InputManifest}: published inspector modules require their original scope: {pattern}");
        var included = new[] { inspector, inspectorInterface }.Select(FileMapGlob.Create).ToArray();
        var excluded = set.Exclude.Select(FileMapGlob.Create).ToArray();
        if (!set.Exclude.Contains("**/.lake/**", StringComparer.Ordinal)
            || paths.Any(path => !RepoPath.TryCreate(path, out _) || !included.Any(glob => glob.IsMatch(path))
                || excluded.Any(glob => glob.IsMatch(path))))
            throw new InvalidDataException($"{InputManifest}: installed inspector module differs from its source scope");
    }

    internal static string[] InspectorReportFiles(RepositorySnapshot snapshot) =>
        RequiredReportFiles(snapshot, path => path.StartsWith("tools/lean-inspector/", StringComparison.Ordinal), "inspector");

    internal static string[] ReportShellFiles(RepositorySnapshot snapshot, string[] additionalScripts)
    {
        EngineeringProjectSchema.ValidateInputPaths(additionalScripts, "additional report scripts");
        var additional = additionalScripts.ToHashSet(StringComparer.Ordinal);
        foreach (var path in additional)
            if (!path.StartsWith("tools/scripts/", StringComparison.Ordinal) || path.StartsWith("tools/scripts/report/", StringComparison.Ordinal)
                || path.Contains('[') || path.Contains(']'))
                throw new InvalidDataException($"{InputManifest}: invalid additional report script: {path}");
        var files = RequiredReportFiles(snapshot, path => additional.Contains(path)
            || Path.GetDirectoryName(path) == "tools/scripts/report" && path.EndsWith(".sh", StringComparison.Ordinal), "report shell");
        foreach (var path in additional)
            if (!files.Contains(path, StringComparer.Ordinal))
                throw new InvalidDataException($"{InputManifest}: additional report script requires a native literal input: {path}");
        return files;
    }

    private static string[] RequiredReportFiles(RepositorySnapshot snapshot, Func<string, bool> select, string group)
    {
        var scope = ScopeElement(NativeManifest(snapshot), "lean-report").Deserialize<PathSet>(Options);
        if (scope?.Include is null || scope.Exclude is null)
            throw new InvalidDataException($"{InputManifest}: invalid report producer scope");
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var include in scope.Include)
        {
            if (include?.Pattern is null) throw new InvalidDataException($"{InputManifest}: invalid report include");
            if (!select(include.Pattern)) continue;
            if (include.Optional || !RepoPath.TryCreate(include.Pattern, out _) || !files.Add(include.Pattern))
                throw new InvalidDataException($"{InputManifest}: expected a unique required {group} input: {include.Pattern}");
        }
        if (files.Count == 0) throw new InvalidDataException($"{InputManifest}: empty {group} report scope");
        return files.ToArray();
    }

    private static JsonElement NativeManifest(RepositorySnapshot snapshot)
    {
        if (!snapshot.TryGetFile(InputManifest, out var file))
            throw new InvalidDataException($"missing report input manifest: {InputManifest}");
        return JsonSerializer.Deserialize<JsonElement>(file.Text, Options);
    }

    private static JsonElement ScopeElement(JsonElement manifest, string scope)
    {
        if (manifest.ValueKind != JsonValueKind.Object
            || !manifest.TryGetProperty("producer_scopes", out var scopes) || scopes.ValueKind != JsonValueKind.Object
            || !scopes.TryGetProperty(scope, out var selected) || selected.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{InputManifest}: absent registered scope: {scope}");
        return selected;
    }
}
