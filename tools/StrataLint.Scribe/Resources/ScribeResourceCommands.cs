namespace StrataLint.Scribe;

internal static class ScribeResourceCommands
{
    internal const string Usage = "usage: resources pack --out <file> | resources verify --pack <file>"
        + " | resources release --out <directory>"
        + " | resources verify-release --dir <directory> [--total-sha256 <digest>]";

    internal static int Run(IReadOnlyList<string> arguments, string workingDirectory,
        Func<string> repositoryRoot, TextWriter output, TextWriter error, TextReader? input = null)
    {
        if (arguments is ["resources", "--filemap-reader"])
        {
            output.WriteLine(typeof(ScribeResourceCommands).FullName);
            return 0;
        }

        if (arguments.Count > 1 && arguments[1] is "release" or "verify-release")
            return ScribeReleaseCommands.Run(arguments, workingDirectory, repositoryRoot, output, error);

        // Request each protocol explicitly so incompatible readers exit before
        // the parent waits for a frame they cannot produce.
        var protocol = arguments switch
        {
            ["resources", "--fetch-reader", "--pack", _, "--structure"] => FetchProtocol.Structure,
            ["resources", "--fetch-reader", "--pack", _, "--entry-digests", "--manifest-total"] => FetchProtocol.Total,
            ["resources", "--fetch-reader", "--pack", _, "--entry-digests"] => FetchProtocol.Entries,
            _ => FetchProtocol.Members,
        };
        if ((protocol == FetchProtocol.Members && arguments.Count != 4)
            || arguments[1] is not ("pack" or "verify" or "--fetch-reader")
            || arguments[2] != (arguments[1] == "pack" ? "--out" : "--pack")
            || string.IsNullOrWhiteSpace(arguments[3]))
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var path = Path.GetFullPath(arguments[3], workingDirectory);
            if (arguments[1] == "pack")
            {
                var result = ScribeResourceScriptPacker.Write(repositoryRoot(), path);
                if (!result.Failures.IsEmpty)
                {
                    foreach (var failure in result.Failures) error.WriteLine(failure);
                    return 1;
                }
                var manifest = result.Manifest!;
                var summary = FormattableString.Invariant(
                    $"resources pack: entries={manifest.EntryCount} uncompressedBytes={manifest.TotalUncompressedBytes} totalSha256={manifest.TotalSha256}");
                output.WriteLine(summary);
                return 0;
            }

            var fetchReader = arguments[1] == "--fetch-reader";
            var pack = fetchReader
                ? ScribeResourcePack.OpenForFetch(path, input ?? Console.In, output, protocol)
                : ScribeResourcePack.Open(path);
            foreach (var entry in pack.Manifest.Entries)
            {
                try
                {
                    _ = pack.Read(entry.Gid);
                }
                catch (ScribeResourceException exception)
                {
                    error.WriteLine($"{entry.Gid}: {exception.Message}");
                    return 1;
                }
            }
            // The fetch parent owns the decisions requested over the pipe.
            if (fetchReader)
                output.Write(FormattableString.Invariant($"payloads\t{pack.Manifest.EntryCount}\t{pack.Manifest.TotalSha256}\n"));
            else
                output.WriteLine(FormattableString.Invariant(
                    $"resources verify: entries={pack.Manifest.EntryCount} totalSha256={pack.Manifest.TotalSha256}"));
            return 0;
        }
        catch (ScribeResourcePackException exception) when (exception.ReasonCode is
            ScribeResourcePackErrorCode.EntryDigestMismatch or ScribeResourcePackErrorCode.TotalDigestMismatch)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or FormatException or InvalidOperationException)
        {
            error.WriteLine(exception.Message);
            return 2;
        }
    }
}
