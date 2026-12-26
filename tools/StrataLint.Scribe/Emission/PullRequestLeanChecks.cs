using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal sealed record PullRequestLeanPlan(ImmutableArray<string> Targets, ImmutableArray<string> Programs,
    ImmutableArray<string> Paths, ImmutableDictionary<string, string[]> Definitions);

internal static class PullRequestLeanChecks
{
    private const string Inspector = "tools/lean-inspector/";
    private const string Interface = "tools/lean-inspector-interface/";

    // Resolve Lake's module name independently of whether the file survived the diff.
    private static string? Module(string path)
    {
        if (LeanClosureValidator.IsReportLean(path)) return path[..^5].Replace('/', '.');
        if (!path.EndsWith(".lean", StringComparison.Ordinal) || path.EndsWith("/lakefile.lean", StringComparison.Ordinal))
            return null;
        if (path.StartsWith("src/", StringComparison.Ordinal)) return path[4..^5].Replace('/', '.');
        var prefix = path.StartsWith(Inspector, StringComparison.Ordinal) ? Inspector : Interface;
        return path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..^5].Replace('/', '.') : null;
    }

    private static RepositorySnapshot Sources(string root)
    {
        var raw = GitRepositorySnapshotReader.ReadCurrent(root, readContents: path => Module(path) is not null
            || FrozenStatePath.IsUnderRoot(path) || path == ReportProducerScope.InputManifest,
            pathspecs: ["D5", "Reg", "src", "Trureturing.lean", Inspector, Interface, "Golden/Frozen/state",
                ReportProducerScope.InputManifest, ":(glob)Meta/*"]);
        return SnapshotDecoder.Decode(raw) switch
        {
            SnapshotDecodeOutcome.Decoded accepted => accepted.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
    }

    internal static int Plan(string root, string manifest, TextWriter output, string? baseRevision = null) =>
        Plan(root, RetiredToolsInventory.AffectedPaths(manifest, baseRevision is not null), output,
            observe => ToolsRelease.PlannerChanges(root, baseRevision!,
                (digest, hasCurrentTools) => RetiredToolsInventory.Read(root, digest, hasCurrentTools),
                observe).Select(change => change.Path),
            (changes, archive) => ReadSnapshots(root, baseRevision, changes, archive));

    internal static int Plan(string root, AffectedSelection selection, TextWriter output,
        Func<Action<string>, IEnumerable<string>> compareArchive,
        Func<RawChangeSet, string?, (RepositorySnapshot Current, RepositorySnapshot? Baseline)> readSnapshots,
        Func<RepositorySnapshot, PublishedLeanProject.Inputs?>? readLean = null,
        Func<string, IReadOnlyList<string>, ReadOnlyMemory<byte>, bool>? decide = null)
    {
        string? archive = null;
        var changes = selection.SemanticChanges(() => compareArchive(digest => archive = digest));
        var (snapshot, baseline) = readSnapshots(changes, archive);
        var plan = CreatePlan(root, snapshot, changes, archive, selection.Explicit, baseline, readLean, decide);
        output.WriteLine(JsonSerializer.Serialize(plan, JsonSerializerOptions.Web));
        return 0;
    }

    private static (RepositorySnapshot, RepositorySnapshot?) ReadSnapshots(string root, string? baseRevision,
        RawChangeSet changes, string? archive)
    {
        var frozenPaths = changes.Paths.Select(static path => path.Value)
            .Where(FrozenStatePath.IsUnderRoot).ToHashSet(StringComparer.Ordinal);
        var needImports = frozenPaths.Count > 0 || changes.Paths.Any(path => Module(path.Value) is not null);
        var raw = GitRepositorySnapshotReader.ReadCurrent(root, readContents: path =>
            needImports && Module(path) is not null
            || archive is not null && path == PublishedLeanProject.ProfilePath
            || frozenPaths.Contains(path)
            || path == ReportProducerScope.InputManifest || path.StartsWith("Meta/", StringComparison.Ordinal)
            || path.StartsWith("Golden/Projection/", StringComparison.Ordinal));
        var snapshot = Decode(raw);
        var baseline = baseRevision is null || frozenPaths.Count == 0 ? null
            : Decode(GitRepositorySnapshotReader.ReadRevision(root, baseRevision, [.. frozenPaths]));
        return (snapshot, baseline);
    }

    private static RepositorySnapshot Decode(RawRepositorySnapshot raw) => SnapshotDecoder.Decode(raw) switch
        {
            SnapshotDecodeOutcome.Decoded accepted => accepted.Snapshot,
            SnapshotDecodeOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };

    internal static PullRequestLeanPlan CreatePlan(string root, RepositorySnapshot snapshot, RawChangeSet changes,
        string? archive = null, ImmutableArray<string> explicitPaths = default, RepositorySnapshot? baseline = null,
        Func<RepositorySnapshot, PublishedLeanProject.Inputs?>? readLean = null,
        Func<string, IReadOnlyList<string>, ReadOnlyMemory<byte>, bool>? decide = null)
    {
        ImmutableArray<string> paths = [.. changes.Paths.Select(path => path.Value)];
        var scribePaths = paths.ToHashSet(StringComparer.Ordinal);
        foreach (var path in paths.Where(path => path.StartsWith("Blueprint/", StringComparison.Ordinal)))
        {
            var stem = path.EndsWith(".md", StringComparison.Ordinal) ? path[..^3]
                : path.EndsWith(".scribe.cs", StringComparison.Ordinal) ? path[..^10] : null;
            if (stem is null) continue;
            if (snapshot.TryGetFile(stem + ".md", out _) && !snapshot.TryGetFile(stem + ".scribe.cs", out _))
                throw new InvalidDataException("Blueprint markdown has no matching .scribe.cs source: " + stem + ".md");
            scribePaths.Add(stem + ".scribe.cs");
        }
        readLean ??= static current => PublishedLeanProject.Read(current,
            Environment.GetEnvironmentVariable(PublishedLeanProject.EnvironmentKey));
        var lean = readLean(snapshot);
        // Only synthetic import seeds may be equivalent. Projection keeps the entire change set.
        var retained = RetiredToolsInventory.UnchangedModules(root, archive, snapshot, lean, changes, explicitPaths, decide);
        var changed = paths.Where(path => retained?.Contains(path) != true)
            .Select(Module).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var programs = new HashSet<string>(StringComparer.Ordinal);
        AddFrozenSeeds(paths, snapshot, baseline, changed, targets);
        foreach (var path in paths)
        {
            if (path.StartsWith("D5/", StringComparison.Ordinal) && path.EndsWith(".lean", StringComparison.Ordinal)
                && snapshot.TryGetFile("Reg/" + path, out var mirror))
                targets.Add(LeanImportClosure.ModuleName(mirror.Path));
        }
        if (changed.Count > 0)
            AddAffectedModules(lean?.ModuleSources ?? snapshot, changed, targets, programs,
                includeInternal: paths.Any(path => path.StartsWith("src/", StringComparison.Ordinal) && Module(path) is not null));
        var selected = ScribeDefinitionSelector.Select(
            path => snapshot.TryGetFile(path, out var file) ? file.RawBytes.ToArray() : null, scribePaths);
        if (!selected.IsSuccess) throw new InvalidDataException(selected.Failure);
        var definitions = selected.Paths.IsEmpty ? ImmutableDictionary<string, string[]>.Empty
            : ScribeLeanInputs.ByDefinition(root, selected);
        targets.UnionWith(definitions.Values.SelectMany(static roots => roots));
        if (StatementProjectionReconciliation.IsAffectedBy(snapshot, changes, lean))
            targets.UnionWith(StatementProjectionFixtureLoader.LoadStatements(root).Keys.Select(LeanImportClosure.ModuleName));
        if (targets.Count > 0 && snapshot.TryGetFile(RepositoryRules.AxiomDebtPath, out var debt))
            targets.Add(LeanImportClosure.ModuleName(debt.Path));
        return new([.. targets.Order(StringComparer.Ordinal)], [.. programs.Order(StringComparer.Ordinal)],
            selected.Paths, definitions);
    }

    private static void AddFrozenSeeds(ImmutableArray<string> paths, RepositorySnapshot snapshot,
        RepositorySnapshot? baseline, HashSet<string> changed, HashSet<string> targets)
    {
        var rows = new List<(string Module, RepositoryFile? Before, RepositoryFile? After)>();
        // Bound aggregate transport and decoded records without splitting a file pair.
        const int batchBytes = 16 * 1024 * 1024;
        long bytes = sizeof(int);
        foreach (var path in paths)
        {
            if (!FrozenStatePath.IsUnderRoot(path)) continue;
            snapshot.TryGetFile(path, out var current);
            if (!FrozenStatePath.TryToModulePath(path, out var owner)
                || !snapshot.Files.ContainsKey(owner) || Module(owner.Value) is not { } module)
            {
                if (current is null) continue;
                // An earlier pair can have a malformed record. Decode that prefix first.
                Flush();
                throw new InvalidDataException("invalid frozen state owner: " + path);
            }

            RepositoryFile? previous = null;
            if (LeanClosureValidator.IsReportLean(owner.Value))
                baseline?.TryGetFile(path, out previous);
            var after = current is { ContentWasRead: true } ? current : null;
            long size = 2 * sizeof(int);
            if (previous is not null && after is not null)
                size += (long)previous.RawBytes.Length + after.RawBytes.Length;
            if (bytes + size > batchBytes) Flush();
            rows.Add((module, previous, after));
            bytes += size;
        }
        Flush();

        void Flush()
        {
            if (rows.Count == 0) return;
            var decode = RetiredToolsInventory.FrozenSelection("lean-frozen-files", rows.Count, writer =>
            {
                foreach (var row in rows)
                {
                    // Preserve presence. Rust never compares bytes without both files.
                    WriteFile(writer, row.Before, row.After is not null);
                    WriteFile(writer, row.After, row.Before is not null);
                }
            });
            var pairs = new List<(FrozenStateRecord Before, FrozenStateRecord After)>();
            for (var i = 0; i < rows.Count; ++i)
            {
                if (decode[i] == 0) continue;
                if (rows[i] is not { Before: { } before, After: { } after })
                    throw new InvalidDataException("missing frozen file requested for decoding");
                pairs.Add((FrozenStateRecordLoader.Load(before), FrozenStateRecordLoader.Load(after)));
            }

            var ownerOnly = RetiredToolsInventory.FrozenSelection("lean-frozen-records", pairs.Count, writer =>
            {
                foreach (var pair in pairs)
                {
                    WriteRecord(writer, pair.Before);
                    WriteRecord(writer, pair.After);
                }
            });
            var next = 0;
            for (var i = 0; i < rows.Count; ++i)
            {
                // An explicit source seed stays in the graph even if the same owner has new annotations.
                if (decode[i] == 1 && ownerOnly[next++] == 1) targets.Add(rows[i].Module);
                else changed.Add(rows[i].Module);
            }
            rows.Clear();
            bytes = sizeof(int);
        }
    }

    private static void WriteFile(RetiredToolsInventory.FrozenFrame writer, RepositoryFile? file, bool includeBody)
    {
        if (file is null)
        {
            writer.Write(-1);
            return;
        }
        writer.Write(includeBody ? file.RawBytes.Length : 0);
        if (includeBody) writer.Write(file.RawBytes.AsMemory());
    }

    private static void WriteRecord(RetiredToolsInventory.FrozenFrame writer, FrozenStateRecord record)
    {
        void Text(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        Text(record.StatementId.Value);
        writer.Write(record.Declarations.Length);
        foreach (var declaration in record.Declarations)
        {
            Text(declaration.DeclarationNameKey);
            Text(declaration.Kind);
        }
    }

    private static void AddAffectedModules(RepositorySnapshot snapshot, HashSet<string> changed,
        HashSet<string> targets, HashSet<string> programs, bool includeInternal)
    {
        // Names never cross the process boundary. Seed IDs come first in the
        // original order, followed by any additional sources and dependencies.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new List<string>();
        int Id(string name)
        {
            if (ids.TryGetValue(name, out var id)) return id;
            id = names.Count;
            names.Add(name);
            ids.Add(name, id);
            return id;
        }

        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(0); // ID count
        writer.Write(changed.Count);
        writer.Write(0); // source count
        foreach (var seed in changed)
        {
            Id(seed);
            writer.Write(snapshot.TryGetFile(FrozenStatePath.Root + seed.Replace('.', '/') + ".lean.json", out _));
        }
        var sources = 0;
        foreach (var file in snapshot.Files.Values)
        {
            if (!includeInternal && file.Path.Value.StartsWith("src/", StringComparison.Ordinal)) continue;
            if (Module(file.Path.Value) is not { } name) continue;
            ++sources;
            writer.Write(Id(name));
            var path = Encoding.UTF8.GetBytes(file.Path.Value);
            writer.Write(path.Length);
            writer.Write(path);

            var imports = LeanSourceCatalog.ParseFileImports(file);
            var references = RepositoryRules.TryHeader(file, out var header)
                && UtilitySyntax.TryParse(header.Utility, out var utility, out _) && utility is not null
                ? UtilityDeclarationValidator.DeclarationReferences(utility).ToArray() : [];
            writer.Write(imports.Length + references.Length);
            foreach (var dependency in imports) writer.Write(Id(dependency));
            foreach (var reference in references) writer.Write(Id(LeanImportClosure.ModuleName(reference.Path)));
        }

        input.Position = 0;
        writer.Write(names.Count);
        input.Position = 8;
        writer.Write(sources);
        var reply = RetiredToolsInventory.AffectedModules(
            input.GetBuffer().AsMemory(0, (int)input.Length), names.Count);
        if (reply is [3, _, _, _, _])
        {
            var missing = BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(1));
            if (missing >= 0 && missing < changed.Count)
                throw new InvalidDataException("frozen module is missing: " + names[missing]);
        }
        if (reply.Length != names.Count + 1 || reply[0] != 0 || reply.AsSpan(1).ContainsAnyExceptInRange((byte)0, (byte)2))
            throw new InvalidDataException("invalid Lean import closure response");
        for (var i = 0; i < names.Count; ++i)
        {
            if (reply[i + 1] == 1) targets.Add(names[i]);
            if (reply[i + 1] == 2) programs.Add(names[i]);
        }
    }

    internal static ImmutableArray<RuleFinding> ProofFindings(LeanAxiomReport report) =>
        RepositoryRules.Sorry(report).AddRange(RepositoryRules.Axioms(report));

    internal static int Check(string root, string? artifact, ImmutableArray<string> targets,
        ImmutableArray<string> paths, TextWriter output, TextWriter error)
    {
        if (targets.IsEmpty)
        {
            if (artifact is not null)
                throw new InvalidDataException("omit --report when the Lean target manifest is empty");
            var selection = ScribeDefinitionSelector.Select(root, paths);
            if (!selection.IsSuccess)
                throw new InvalidDataException(selection.Failure);
            if (!selection.Paths.IsEmpty)
                throw new InvalidDataException("selected Scribe definitions require Lean targets");
            return ScribeContentChecks.Run(root, paths, LeanAxiomReport.CreateScoped(new Dictionary<string, LeanFileReport>()), true, output, error);
        }
        if (artifact is null)
            throw new InvalidDataException("nonempty Lean targets require --report");

        var snapshot = Sources(root);
        var scope = LeanReportScope.Create(snapshot, targets.Select(RepoPath.CreateKnown));
        var report = RawLeanReportArtifact.ReadFileForScope(artifact, scope, validateMaterials: true);
        var lean = LeanClosureValidator.Validate(scope.SourceSnapshot, report) switch
        {
            LeanValidationOutcome.Accepted accepted => accepted.Capability,
            LeanValidationOutcome.InfrastructureFailure failure => throw new InvalidDataException(failure.Message),
        };
        var frozen = snapshot.Files.Values.Where(file => FrozenStatePath.TryToModulePath(file.Path.Value, out var owner)
            && scope.Paths.Contains(owner));
        var findings = RepositoryRules.FrozenStates(scope.SourceSnapshot, lean, frozen).AddRange(ProofFindings(report));
        foreach (var finding in findings) error.WriteLine(finding.Path + ": " + finding.Message);
        if (!findings.IsEmpty) return 1;
        var emitted = ScribeEmitter.EmitPaths(root, paths, true, output, error, report);
        return emitted != 0 ? emitted : ScribeContentChecks.Run(root, paths, report, true, output, error);
    }
}
