using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace AmneziaGeo.Server.Updates;

public sealed partial class ReleaseStore
{
    private volatile string? _downloadTokenHash;

    /// <summary>
    /// Requires a token to read releases.
    /// </summary>
    public bool HasDownloadToken => _downloadTokenHash is not null;

    /// <summary>
    /// Applies the download credential.
    /// </summary>
    public void SetDownloadTokenHash(string? hash)
    {
        _downloadTokenHash = hash;
    }

    internal static string? DownloadHash(string token)
    {
        if (token.Length == 0)
        {
            return null;
        }

        var bytes = Encoding.ASCII.GetBytes(token);
        var digest = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(digest);
    }

    internal bool AllowsDownload(HttpContext context)
    {
        var expected = _downloadTokenHash;
        if (expected is null)
        {
            return true;
        }

        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length is <= 7 or > 4103)
        {
            return false;
        }

        var token = header[7..];
        return MatchesDownloadToken(expected, token);
    }

    internal bool MatchesDownloadToken(string token) => MatchesDownloadToken(_downloadTokenHash, token);

    /// <summary>
    /// Checks a credential against the saved download token.
    /// </summary>
    public static bool MatchesDownloadToken(string? expected, string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (expected is null || token.Length is 0 or > 4096 || token.Any(c => c is < '!' or > '~'))
        {
            return false;
        }

        var digest = DownloadHash(token);
        var held = Encoding.ASCII.GetBytes(expected);
        var supplied = Encoding.ASCII.GetBytes(digest!);
        return CryptographicOperations.FixedTimeEquals(held, supplied);
    }
}
