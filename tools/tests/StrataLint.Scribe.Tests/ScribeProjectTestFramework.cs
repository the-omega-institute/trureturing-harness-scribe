using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("StrataLint.Scribe.Tests.ScribeProjectTestFramework", "StrataLint.Scribe.Tests")]

namespace StrataLint.Scribe.Tests;

public sealed class ScribeProjectTestFramework : XunitTestFramework
{
    public ScribeProjectTestFramework(IMessageSink diagnostics) : base(diagnostics)
    {
        // VSTest starts each test host in the directory containing the assembly.
        var checkout = Environment.GetEnvironmentVariable("TRURETURING_SCRIBE_TEST_CHECKOUT");
        if (!string.IsNullOrEmpty(checkout) && Directory.Exists(checkout))
            Directory.SetCurrentDirectory(checkout);
    }
}
