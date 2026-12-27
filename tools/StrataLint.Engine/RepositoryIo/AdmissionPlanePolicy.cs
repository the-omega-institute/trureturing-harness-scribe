using Tomlyn.Model;

namespace StrataLint.Engine;

internal sealed class FileMapParseException(string location, string message, Exception? inner = null)
    : FormatException($"Invalid FILEMAP at {location}: {message}.", inner);

internal static class FileMapTomlTables
{
    internal static TomlTable[] Parse(object? value, string location, bool allowEmpty)
    {
        var tables = value switch
        {
            TomlTableArray tableArray => tableArray.Cast<TomlTable>().ToArray(),
            TomlArray array when array.All(static item => item is TomlTable) =>
                array.Cast<TomlTable>().ToArray(),
            _ => throw Invalid(location, "files must be an array containing only tables"),
        };
        if (!allowEmpty && tables.Length == 0)
        {
            throw Invalid(location, "files must contain at least one entry");
        }

        return tables;
    }

    private static FormatException Invalid(string location, string message) =>
        new($"Invalid FILEMAP at {location}: {message}.");
}

internal static class AdmissionPlanePolicy
{
    internal const string FileMapPath = "Meta/FILEMAP.toml";
}
