using Trureturing.Truth;

if (args is not [var directory, var expected])
{
    Console.Error.WriteLine("usage: Truth.Verify BUNDLE_DIRECTORY EXPECTED_SHA256_DIGEST");
    return 2;
}
try
{
    var verified = TruthReleaseVerification.VerifyNative(directory, expected);
    Console.WriteLine(verified.ReleaseDigest);
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
    or FormatException or InvalidOperationException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
