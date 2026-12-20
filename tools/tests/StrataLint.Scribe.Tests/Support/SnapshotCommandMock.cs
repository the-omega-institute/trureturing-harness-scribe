using System.Text;
using StrataLint.Engine;

namespace StrataLint.Scribe.Tests;

internal sealed class SnapshotCommandMock : IDisposable
{
    private readonly Func<string, string, IReadOnlyList<string>, byte[]>? previous = GitRepositorySnapshotReader.ReadCommand.Value;
    internal string Root { get; set; }
    internal List<string> Tracked { get; } = [];
    internal List<string> Untracked { get; } = [];

    internal SnapshotCommandMock(string root)
    {
        Root = root;
        GitRepositorySnapshotReader.ReadCommand.Value = Read;
    }

    private byte[] Read(string program, string cwd, IReadOnlyList<string> arguments)
    {
        if (program == "readlink")
        {
            Assert.Equal(Root, cwd);
            return Encoding.UTF8.GetBytes(new FileInfo(Assert.Single(arguments)).LinkTarget + "\n");
        }
        Assert.Equal("git", program);
        if (arguments.SequenceEqual(["rev-parse", "--show-toplevel"]))
            return Encoding.UTF8.GetBytes(Root + "\n");
        Assert.Equal(Root, cwd);
        Assert.Equal("ls-files", arguments[0]);
        var separator = arguments.ToList().IndexOf("--");
        var scopes = separator < 0 ? [] : arguments.Skip(separator + 1).ToArray();
        bool Selected(string path) => scopes.Length == 0 || scopes.Any(scope =>
        {
            if (scope.StartsWith(":(literal)", StringComparison.Ordinal)) return path == scope[10..];
            if (scope.StartsWith(":(glob)", StringComparison.Ordinal))
                return System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(scope.AsSpan(7), path);
            return path == scope || path.StartsWith(scope + "/", StringComparison.Ordinal);
        });
        var indexed = arguments.Contains("--stage");
        Assert.Equal(indexed ? ["ls-files", "--stage", "-z"]
            : ["ls-files", "--others", "--exclude-standard", "-z"], arguments.Take(indexed ? 3 : 4));
        var paths = indexed ? Tracked : Untracked;
        return Encoding.UTF8.GetBytes(string.Concat(paths.Where(Selected).Select(path => indexed
            ? "100644 " + new string('a', 40) + " 0\t" + path + "\0" : path + "\0")));
    }

    public void Dispose() => GitRepositorySnapshotReader.ReadCommand.Value = previous;
}
