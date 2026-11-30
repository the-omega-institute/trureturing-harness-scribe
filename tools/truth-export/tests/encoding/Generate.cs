#:property PublishAot=false
using System.Text.Encodings.Web;

// The Truth wire format uses this encoder for JSON string contents.
var allowed = new byte[65536 / 8];
for (int code = 0; code < 65536; code++)
{
    if (System.Text.Rune.IsValid(code) && !JavaScriptEncoder.UnsafeRelaxedJsonEscaping.WillEncode(code))
        allowed[code / 8] |= (byte)(1 << (code % 8));
}
File.WriteAllBytes(args.Single(), allowed);
