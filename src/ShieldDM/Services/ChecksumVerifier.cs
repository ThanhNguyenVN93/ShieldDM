using System.Security.Cryptography;

namespace ShieldDM.Services;

/// <summary>
/// Verifies downloaded files against expected SHA-256, SHA-1, or MD5 checksums.
/// </summary>
public static class ChecksumVerifier
{
    public static async Task<(bool IsValid, string Algorithm, string ActualHex)> VerifyFileAsync(
        string filePath,
        string expectedRaw,
        CancellationToken ct = default)
    {
        string normalized = expectedRaw.Trim();
        int colon = normalized.IndexOf(':');
        if (colon > 0)
            normalized = normalized[(colon + 1)..].Trim();

        string algorithm;
        byte[] hashBytes;
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131_072, useAsync: true);

        if (normalized.Length == 32)
        {
            algorithm = "MD5";
            hashBytes = await MD5.HashDataAsync(fs, ct);
        }
        else if (normalized.Length == 40)
        {
            algorithm = "SHA-1";
            hashBytes = await SHA1.HashDataAsync(fs, ct);
        }
        else
        {
            algorithm = "SHA-256";
            hashBytes = await SHA256.HashDataAsync(fs, ct);
        }

        string actual = Convert.ToHexString(hashBytes).ToLowerInvariant();
        bool match = string.Equals(actual, normalized, StringComparison.OrdinalIgnoreCase);
        return (match, algorithm, actual);
    }
}
