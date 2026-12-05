using System.Collections.Immutable;
using System.Text.Json;
using StrataLint.Engine;

namespace StrataLint.Scribe;

internal static class ForkFrozenBindings
{
    private sealed record Request(string Report, string[] Roots);

    internal static int Write(string root, string requestFile, TextWriter output)
    {
        var request = JsonSerializer.Deserialize<Request>(File.ReadAllBytes(requestFile));
        if (request is null || string.IsNullOrWhiteSpace(request.Report) || request.Roots is not { Length: > 0 })
            throw new FormatException("missing fork report or roots");

        var report = LeanCompiledArtifactReports.ReadScopedRepositoryFiles(root, request.Roots, request.Report);
        var modules = new List<object>();
        foreach (var (path, module) in report.Files.OrderBy(pair => pair.Key.Value, StringComparer.Ordinal))
        {
            if (!path.Value.StartsWith("D5/", StringComparison.Ordinal)) continue;
            if (module.Error is not null) throw new FormatException(path.Value + ": " + module.Error);
            var pin = FrozenStatePath.FromModulePath(path);
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(Path.Combine(root, pin.Value));
            }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }

            var stored = FrozenStateRecordLoader.Load(new RepositoryFile(pin,
                ImmutableArray.CreateRange(bytes), false, null, true));
            var compiled = FrozenStateRecord.FromReport(path, module);
            var measured = module.Declarations.Where(d => d.IncludeInStatement)
                .ToDictionary(d => (d.NameKey, d.Kind));
            modules.Add(new
            {
                path = path.Value,
                stored_statement = stored.StatementId.Value,
                compiled_statement = compiled.StatementId.Value,
                stored = stored.Declarations.Select(d => new
                {
                    name = d.DeclarationNameKey, kind = d.Kind,
                    official_type = d.StrictOmega?.OfficialStatementTypeAddress,
                }),
                compiled = compiled.Declarations.Select(d => new
                {
                    name = d.DeclarationNameKey, kind = d.Kind,
                    official_type = measured[d.Identity].StatementTypeAddress,
                }),
            });
        }
        output.WriteLine(JsonSerializer.Serialize(modules));
        return 0;
    }
}
