using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trureturing.Truth;

namespace StrataLint.Engine;

internal static class RawLeanReportArtifact
{
    internal const string Schema = "stratalint-raw-lean-report-v4";
    internal const string ScopedSchema = "stratalint-scoped-lean-report-v2";
    internal const string ScopedFactSchema = "stratalint-scoped-lean-report-facts-v1";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal enum Binding
    {
        UnknownModule = 1,
        UnexpectedPath = 2,
        ReadSource = 3,
        StaleSource = 4,
        Ordinary = 5,
        ReadSingleton = 6,
        ProtectedMismatch = 7,
        Protected = 8,
    }

    internal readonly record struct ModuleRow(JsonElement Element, string Path, string? ExpectedPath,
        RepositoryFile? Source, string? Selected)
    {
        internal string ClaimedHash => RequiredString(Element, "source_sha256");
        internal string SourceHash => Sha256(Source!.RawBytes.AsSpan());

        internal string SingletonHash()
        {
            // Origin.report_sha256 binds the raw-v4 singleton including its final LF.
            var singleton = "{\"modules\": [" + Element.GetRawText() + "], \"schema\": \"" + Schema + "\"}\n";
            return Convert.ToHexStringLower(SHA256.HashData(StrictUtf8.GetBytes(singleton)));
        }
    }

    internal static LeanAxiomReport ReadFileForScope(
        string path, LeanReportScope scope, Func<ModuleRow, Binding> bind)
    {
        ArgumentNullException.ThrowIfNull(bind);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(scope);
        var fullPath = Path.GetFullPath(path);
        return Read(
            File.ReadAllBytes(fullPath),
            scope.SourceSnapshot,
            MaterialsPath(fullPath),
            scope, bind);
    }

    private static JsonDocument ReadCanonicalDocument(ReadOnlySpan<byte> bytes)
    {
        var text = StrictUtf8.GetString(bytes);
        ImmutableArray<byte> canonical;
        try
        {
            canonical = StructuredCanonicalWriter.WriteJson(text);
        }
        catch (JsonException exception)
        {
            throw new FormatException("Raw Lean report is not valid JSON.", exception);
        }

        if (!canonical.AsSpan().SequenceEqual(bytes))
        {
            var mismatch = FirstMismatch(canonical.AsSpan(), bytes);
            throw new FormatException(
                "Raw Lean report bytes are not canonical JSON at byte "
                + $"{mismatch}: expected {ByteAt(canonical.AsSpan(), mismatch)}, "
                + $"actual {ByteAt(bytes, mismatch)}.");
        }

        return JsonDocument.Parse(text);
    }

    private static LeanAxiomReport Read(
        ReadOnlySpan<byte> bytes,
        RepositorySnapshot snapshot,
        string materialPath,
        LeanReportScope scope,
        Func<ModuleRow, Binding> bind)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        using var document = ReadCanonicalDocument(bytes);
        var root = document.RootElement;
        RequireProperties(root, ["modules", "schema"], "scoped Lean report");
        var expectedSchema = ScopedSchema;
        var schema = RequiredString(root, "schema");
        var protectedRows = schema == ScopedFactSchema ? ReadProtectedRows() : null;
        var verifiedPaths = new HashSet<string>(StringComparer.Ordinal);
        if (schema != expectedSchema && protectedRows is null)
        {
            throw new FormatException($"Lean report schema must be {expectedSchema}.");
        }

        var expected = ExpectedModules(snapshot).Where(item => scope.Paths.Contains(item.Value.Path))
            .ToDictionary(static item => item.Key, static item => item.Value, StringComparer.Ordinal);
        var reports = new Dictionary<string, LeanFileReport>(StringComparer.Ordinal);
        var materialArchive = StatementMaterialArchive.Open(
            materialPath,
            () => reports.Values
                .SelectMany(static report => report.Declarations)
                .Select(static declaration => declaration.StatementTypeAddress),
            protectedRows is null ? null : () => reports
                .Where(entry => !verifiedPaths.Contains(entry.Key) || scope.Targets.Contains(RepoPath.CreateKnown(entry.Key)))
                .SelectMany(entry => entry.Value.Declarations).Select(decl => decl.StatementTypeAddress));
        string? previousModule = null;
        foreach (var moduleElement in RequiredArray(root, "modules").EnumerateArray())
        {
            var moduleProperties = new List<string> { "declarations", "imports", "module", "source_path", "source_sha256" };
            if (moduleElement.TryGetProperty("information_templates", out _)) moduleProperties.Add("information_templates");
            if (moduleElement.TryGetProperty("utility_refutation", out _)) moduleProperties.Add("utility_refutation");
            if (moduleElement.TryGetProperty("information_registration_errors", out _)) moduleProperties.Add("information_registration_errors");
            RequireProperties(moduleElement, moduleProperties, "raw Lean module");
            var module = RequiredString(moduleElement, "module");
            RequireStrictOrder(previousModule, module, "modules");
            previousModule = module;
            var sourcePath = RequiredString(moduleElement, "source_path");
            expected.TryGetValue(module, out var source);
            var row = new ModuleRow(moduleElement, sourcePath, source.Path?.Value, source.File,
                protectedRows?.GetValueOrDefault(module));
            switch (bind(row))
            {
                case Binding.UnknownModule:
                    throw new FormatException($"Raw Lean report contains unknown module {module}.");
                case Binding.UnexpectedPath:
                    throw new FormatException($"Raw Lean report maps {module} to unexpected path {sourcePath}.");
                case Binding.StaleSource:
                    throw new FormatException($"Raw Lean report source hash does not match {sourcePath}.");
                case Binding.ProtectedMismatch:
                    throw new FormatException("Scoped report differs from protected module: " + module);
                case Binding.Protected:
                    verifiedPaths.Add(sourcePath);
                    break;
                case Binding.Ordinary:
                    break;
                default:
                    throw new InvalidDataException("Invalid scoped Report binding.");
            }
            var imports = ReadSortedStrings(RequiredArray(moduleElement, "imports"), "imports");
            ValidateScopedImports(source.File, imports);
            var declarations = ReadDeclarations(
                RequiredArray(moduleElement, "declarations"),
                materialArchive);
            if (!reports.TryAdd(sourcePath, new LeanFileReport(imports, declarations)
                {
                    Refutation = ReadRefutation(moduleElement, source.File, snapshot),
                    InformationTemplates = moduleElement.TryGetProperty("information_templates", out var templates)
                        ? templates.Clone() : null,
                    InformationRegistrationErrors = moduleElement.TryGetProperty("information_registration_errors", out _)
                        ? ReadSortedStrings(RequiredArray(moduleElement, "information_registration_errors"), "information_registration_errors")
                        : null,
                }))
            {
                throw new FormatException($"Raw Lean report contains duplicate path {sourcePath}.");
            }
        }

        var missing = expected.Values
            .Select(static item => item.Path.Value)
            .Where(path => !reports.ContainsKey(path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw new FormatException(
                "Raw Lean report is missing modules: " + string.Join(", ", missing));
        }

        materialArchive.ValidateScopedStatementIdentities(reports.Where(row => !verifiedPaths.Contains(row.Key)));
        return LeanAxiomReport.CreateScoped(reports);
    }

    private static Dictionary<string, string>? ReadProtectedRows()
    {
        var path = Environment.GetEnvironmentVariable("STRATALINT_REPORT_FACT_SELECTION");
        if (string.IsNullOrEmpty(path)) return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "lean-report-fact-selection-v1")
            throw new FormatException("Invalid protected report selection.");
        return root.GetProperty("rows").EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.GetString() ?? throw new FormatException("Missing protected report digest."),
            StringComparer.Ordinal);
    }

    private static void ValidateScopedImports(RepositoryFile source, ImmutableArray<string> imports)
    {
        var sourceImports = LeanSourceCatalog.ParseFileImports(source, includeImplicitInit: true)
            .Order(StringComparer.Ordinal).ToImmutableArray();
        if (!imports.SequenceEqual(sourceImports))
            throw new FormatException($"Scoped Lean report imports do not match source for {source.Path.Value}.");
    }

    private static LeanRefutationEvidence? ReadRefutation(
        JsonElement module, RepositoryFile source, RepositorySnapshot snapshot)
    {
        if (!module.TryGetProperty("utility_refutation", out var value) || value.ValueKind is JsonValueKind.Null)
            return null;
        RequireProperties(value, ["claim_gid", "claim_source_path", "claim_source_sha256", "result_gid", "is_closed_negation"],
            "utility refutation evidence");
        var claim = RequiredString(value, "claim_gid");
        var result = RequiredString(value, "result_gid");
        var valid = RequiredBoolean(value, "is_closed_negation");
        if (!RepositoryRules.TryHeader(source.Text, out var header)
            || !UtilitySyntax.TryParse(header.Utility, out var declaration, out _)
            || declaration!.BasisKind is not UtilityBasisKind.Refutes
            || declaration.Claim?.Value != claim
            || declaration.Result?.Value != result)
        {
            throw new FormatException($"Utility refutation evidence does not bind the current header: {source.Path.Value}.");
        }

        var claimSource = RefutationClaimSource(snapshot, claim);
        if (RequiredString(value, "claim_source_path") != claimSource.Path.Value
            || RequiredString(value, "claim_source_sha256") != Sha256(claimSource.RawBytes.AsSpan()))
            throw new FormatException($"Utility refutation evidence does not bind the current claim source: {claimSource.Path.Value}.");
        return new(claim, result, valid);
    }

    private static RepositoryFile RefutationClaimSource(RepositorySnapshot snapshot, string claim)
    {
        if (!Gid.TryParse(claim, out var gid) || gid.ToTarget() is not Target.Formal { Declaration: not null } target
            || !snapshot.Files.TryGetValue(target.Path, out var source))
            throw new FormatException($"Refutation claim source is unavailable: {claim}.");
        return source;
    }

    internal static string MaterialsPath(string reportPath) =>
        Path.GetFullPath(reportPath) + ".materials.zip";

    private static ImmutableArray<LeanDeclaration> ReadDeclarations(
        JsonElement declarations,
        StatementMaterialArchive materialArchive)
    {
        var builder = ImmutableArray.CreateBuilder<LeanDeclaration>();
        string? previousNameKey = null;
        foreach (var declarationElement in declarations.EnumerateArray())
        {
            RequireProperties(
                declarationElement,
                [
                    "axioms", "include_in_statement", "kind", "name", "name_key",
                    "statement_id", "type_sha256",
                ],
                "raw Lean declaration");
            var nameKey = RequiredString(declarationElement, "name_key");
            RequireStrictOrder(previousNameKey, nameKey, "declarations");
            previousNameKey = nameKey;
            var statementTypeAddress = RequiredString(declarationElement, "type_sha256");
            var statementId = RequiredString(declarationElement, "statement_id");
            if (!FrozenHashSyntax.IsSha256(statementTypeAddress)
                || !FrozenHashSyntax.IsSha256(statementId))
            {
                throw new FormatException(
                    "Raw Lean declaration statement addresses must be canonical SHA-256 values.");
            }

            builder.Add(new LeanDeclaration(
                RequiredString(declarationElement, "name"),
                RequiredString(declarationElement, "kind"),
                statementTypeAddress,
                statementId,
                ReadSortedStrings(RequiredArray(declarationElement, "axioms"), "axioms"),
                () => materialArchive.Read(statementTypeAddress))
            {
                IncludeInStatement = RequiredBoolean(declarationElement, "include_in_statement"),
                NameKey = nameKey,
            });
        }

        return builder.ToImmutable();
    }

    private sealed class StatementMaterialArchive
    {
        private const string EntryPrefix = "sha256/";
        private readonly Lazy<ArchiveContents> contents;
        private readonly Lazy<bool> addressesValidated;
        private readonly ConcurrentDictionary<string, Lazy<string>> material = new(StringComparer.Ordinal);

        private StatementMaterialArchive(string path, Func<IEnumerable<string>> expectedAddresses, Func<IEnumerable<string>>? requiredAddresses = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(expectedAddresses);
            var fullPath = Path.GetFullPath(path);
            contents = new Lazy<ArchiveContents>(
                () => Load(fullPath),
                LazyThreadSafetyMode.ExecutionAndPublication);
            addressesValidated = new Lazy<bool>(
                () =>
                {
                    ValidateAddresses(expectedAddresses(), requiredAddresses?.Invoke(), contents.Value);
                    return true;
                },
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        internal static StatementMaterialArchive Open(
            string path,
            Func<IEnumerable<string>> expectedAddresses, Func<IEnumerable<string>>? requiredAddresses = null) =>
            new(path, expectedAddresses, requiredAddresses);

        private static ArchiveContents Load(string path)
        {
            if (!File.Exists(path))
            {
                throw new InvalidDataException($"Lean statement material archive is missing: {path}");
            }

            FileStream? stream = null;
            ZipArchive? archive = null;
            try
            {
                // The archive can exceed the managed array limit. Keep its
                // seekable file open for lazy reads, including after a producer
                // replaces the pathname with a newer completed archive.
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                archive = new ZipArchive(stream, ZipArchiveMode.Read);
                var builder = ImmutableDictionary.CreateBuilder<string, ZipArchiveEntry>(StringComparer.Ordinal);
                foreach (var entry in archive.Entries)
                {
                    if (!entry.FullName.StartsWith(EntryPrefix, StringComparison.Ordinal)
                        || !FrozenHashSyntax.IsSha256("sha256:" + entry.FullName[EntryPrefix.Length..])
                        || !builder.TryAdd(entry.FullName, entry))
                    {
                        throw new InvalidDataException(
                            $"Lean statement material archive has a malformed or duplicate entry: {path}");
                    }
                }

                var contents = new ArchiveContents(archive, builder.ToImmutable());
                archive = null;
                stream = null;
                return contents;
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException(
                    $"Lean statement material archive is invalid: {path}", exception);
            }
            catch (IOException exception)
            {
                throw new InvalidDataException(
                    $"Lean statement material archive cannot be read: {path}", exception);
            }
            finally
            {
                // Ownership moves to ArchiveContents only after the complete
                // entry index has been validated. Failed loads retain no handle.
                archive?.Dispose();
                stream?.Dispose();
            }
        }

        internal static string EntryName(string address) => EntryPrefix + address[7..];

        private static void ValidateAddresses(
            IEnumerable<string> addresses, IEnumerable<string>? required,
            ArchiveContents archive)
        {
            var expected = addresses
                .Select(EntryName)
                .ToImmutableHashSet(StringComparer.Ordinal);
            var missing = (required?.Select(EntryName) ?? expected)
                .Except(archive.Entries.Keys, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
            if (missing is not null)
            {
                throw new InvalidDataException(
                    $"Lean statement material archive is missing {missing}.");
            }

            var extra = archive.Entries.Keys
                .Except(expected, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
            if (extra is not null)
            {
                throw new InvalidDataException(
                    $"Lean statement material archive has unreferenced entry {extra}.");
            }
        }

        internal string Read(string address)
        {
            if (!FrozenHashSyntax.IsSha256(address))
            {
                throw new InvalidDataException("Lean statement material address is malformed.");
            }

            _ = addressesValidated.Value;
            return material.GetOrAdd(
                address,
                value => new Lazy<string>(
                    () => ReadCore(value),
                    LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }

        internal void ValidateScopedStatementIdentities(IEnumerable<KeyValuePair<string, LeanFileReport>> reports)
        {
            _ = addressesValidated.Value;
            var bytes = new byte[64 * 1024];
            var chars = new char[StrictUtf8.GetMaxCharCount(bytes.Length)];
            foreach (var (path, report) in reports)
            {
                var repoPath = RepoPath.CreateKnown(path);
                foreach (var declaration in report.Declarations)
                {
                    using var statement = FrozenContentHash.Start(FrozenHashDomains.Statement);
                    statement.AppendData(CanonicalStatementWriter.WriteDeclarationPrefix(repoPath, declaration));
                    AppendScopedMaterial(declaration.StatementTypeAddress, bytes, chars, statement);
                    statement.AppendData(CanonicalStatementWriter.DeclarationSuffix);
                    if (!string.Equals(FrozenContentHash.Finish(statement), declaration.PrecomputedStatementId,
                            StringComparison.Ordinal))
                    {
                        throw new InvalidDataException(
                            $"Scoped Lean report statement identity does not match material: {path}:{declaration.Name}.");
                    }
                }
            }
        }

        private void AppendScopedMaterial(string address, byte[] bytes, char[] chars, IncrementalHash statement)
        {
            var archive = contents.Value;
            var entry = GetEntry(archive, address);
            using var raw = FrozenContentHash.Start(FrozenHashDomains.Statement);
            var decoder = StrictUtf8.GetDecoder();
            Action<ReadOnlySpan<byte>> appendEscaped = statement.AppendData;
            try
            {
                lock (archive.Gate)
                {
                    using var stream = entry.Open();
                    // Read exactly the advertised uncompressed size, as demand reads do.
                    var remaining = (int)entry.Length;
                    while (remaining > 0)
                    {
                        var chunk = bytes.AsSpan(0, Math.Min(remaining, bytes.Length));
                        stream.ReadExactly(chunk);
                        remaining -= chunk.Length;
                        raw.AppendData(chunk);
                        var count = decoder.GetChars(chunk, chars, flush: remaining == 0);
                        StructuredCanonicalWriter.WriteJsonStringContent(appendEscaped, chars.AsSpan(0, count));
                    }
                }
            }
            catch (DecoderFallbackException exception)
            {
                throw InvalidMaterialEncoding(address, exception);
            }

            ValidateMaterialHash(address, FrozenContentHash.Finish(raw));
        }

        private static ZipArchiveEntry GetEntry(ArchiveContents archive, string address)
        {
            if (!archive.Entries.TryGetValue(EntryName(address), out var entry))
            {
                throw new InvalidDataException($"Lean statement material is missing for {address}.");
            }
            if (entry.Length > int.MaxValue)
            {
                throw new InvalidDataException($"Lean statement material is too large for {address}.");
            }

            return entry;
        }

        private string ReadCore(string address)
        {
            var archive = contents.Value;
            var entry = GetEntry(archive, address);
            var bytes = new byte[(int)entry.Length];
            lock (archive.Gate)
            {
                using var stream = entry.Open();
                stream.ReadExactly(bytes);
            }

            string value;
            try
            {
                value = StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException exception)
            {
                throw InvalidMaterialEncoding(address, exception);
            }

            ValidateMaterialHash(address, FrozenContentHash.Compute(FrozenHashDomains.Statement, bytes));
            return value;
        }

        private static InvalidDataException InvalidMaterialEncoding(string address, DecoderFallbackException exception) =>
            new($"Lean statement material is not strict UTF-8 for {address}.", exception);

        private static void ValidateMaterialHash(string address, string actual)
        {
            if (!string.Equals(actual, address, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Lean statement material hash mismatch for {address}: actual {actual}.");
            }
        }

        private sealed class ArchiveContents(ZipArchive archive, ImmutableDictionary<string, ZipArchiveEntry> entries)
        {
            internal object Gate { get; } = new();

            internal ZipArchive Archive { get; } = archive;

            internal ImmutableDictionary<string, ZipArchiveEntry> Entries { get; } = entries;
        }
    }

    private static ImmutableArray<string> ReadSortedStrings(JsonElement array, string context)
    {
        var builder = ImmutableArray.CreateBuilder<string>();
        string? previous = null;
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } value)
            {
                throw new FormatException($"Raw Lean report {context} must contain strings.");
            }

            RequireStrictOrder(previous, value, context);
            previous = value;
            builder.Add(value);
        }

        return builder.ToImmutable();
    }

    private static void RequireStrictOrder(string? previous, string current, string context)
    {
        if (previous is not null && string.CompareOrdinal(previous, current) >= 0)
        {
            throw new FormatException($"Raw Lean report {context} must be sorted and unique.");
        }
    }

    private static int FirstMismatch(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        var shared = Math.Min(expected.Length, actual.Length);
        for (var index = 0; index < shared; index++)
        {
            if (expected[index] != actual[index]) return index;
        }

        return shared;
    }

    private static string ByteAt(ReadOnlySpan<byte> bytes, int index) =>
        index < bytes.Length ? $"0x{bytes[index]:x2}" : "end-of-file";

    private static Dictionary<string, (RepoPath Path, RepositoryFile File)> ExpectedModules(
        RepositorySnapshot snapshot) => snapshot.Files
        .Where(static item => LeanClosureValidator.IsReportLean(item.Key.Value))
        .ToDictionary(
            static item => ModuleName(item.Key.Value),
            static item => (item.Key, item.Value),
            StringComparer.Ordinal);

    private static string ModuleName(string path) => path == "Trureturing.lean"
        ? "Trureturing"
        : path[..^5].Replace('/', '.');

    private static string Sha256(ReadOnlySpan<byte> bytes) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static JsonElement RequiredArray(JsonElement element, string property) =>
        element.TryGetProperty(property, out var child) && child.ValueKind == JsonValueKind.Array
            ? child
            : throw new FormatException($"Raw Lean report field {property} must be an array.");

    private static string RequiredString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var child) && child.ValueKind == JsonValueKind.String
            ? child.GetString() ?? throw new FormatException($"Raw Lean report field {property} is null.")
            : throw new FormatException($"Raw Lean report field {property} must be a string.");

    private static bool RequiredBoolean(JsonElement element, string property) =>
        element.TryGetProperty(property, out var child)
            && child.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? child.GetBoolean()
                : throw new FormatException($"Raw Lean report field {property} must be a boolean.");

    private static void RequireProperties(
        JsonElement element,
        IReadOnlyCollection<string> expected,
        string context)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"{context} must be an object.");
        }

        var actual = element.EnumerateObject().Select(static property => property.Name).ToArray();
        if (actual.Length != expected.Count
            || !actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
        {
            throw new FormatException($"{context} has unexpected fields.");
        }
    }
}
