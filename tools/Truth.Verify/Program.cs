using Trureturing.Truth;

if (args is not [var directory, var expected])
{
    Console.Error.WriteLine("usage: Truth.Verify BUNDLE_DIRECTORY EXPECTED_SHA256_DIGEST");
    return 2;
}
try
{
    VerifiedTruthRelease verified;
    var record = new FileInfo(Path.Combine(directory, "truth-release-publication.v1.json"));
    if (record.LinkTarget is not null)
        throw new FormatException("the publication record must be a regular file.");
    if (record.Exists)
    {
        var publication = TruthReleasePublicationReader.Read(File.ReadAllBytes(record.FullName));
        if (publication.ReleaseDigest != expected)
            throw new FormatException("publication digest differs from the external release identity.");
        verified = TruthReleasePublicationVerification.VerifyNative(directory, publication);
    }
    else
        verified = TruthReleaseVerification.VerifyNative(directory, expected);
    Console.WriteLine(verified.ReleaseDigest);
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
    or FormatException or InvalidOperationException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
