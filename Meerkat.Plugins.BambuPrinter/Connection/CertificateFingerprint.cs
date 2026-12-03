using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meerkat.Plugins.BambuPrinter.Connection;

public static class CertificateFingerprint
{
    private const int HexLength = 64;

    public static string Of(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    /// <summary>The hex digits alone, so that a fingerprint written with colons means the same.</summary>
    public static string Normalize(string? fingerprint) =>
        new([.. (fingerprint ?? string.Empty).Where(character => character is not (':' or ' ' or '-')).Select(char.ToUpperInvariant)]);

    public static bool IsValid(string? fingerprint)
    {
        var digits = Normalize(fingerprint);
        return digits.Length == HexLength && digits.All(char.IsAsciiHexDigit);
    }

    /// <summary>False without a pinned fingerprint: nothing is trusted that nobody confirmed.</summary>
    public static bool Matches(X509Certificate? certificate, string? pinned) =>
        certificate is not null && IsValid(pinned) && Of(certificate) == Normalize(pinned);

    /// <summary>"AB:CD:…" as other tools write it, in two lines of 16 pairs so that two can be compared.</summary>
    public static string Display(string? fingerprint) => string.Join(
        '\n',
        Normalize(fingerprint).Chunk(2).Select(pair => new string(pair)).Chunk(16).Select(line => string.Join(':', line)));
}
