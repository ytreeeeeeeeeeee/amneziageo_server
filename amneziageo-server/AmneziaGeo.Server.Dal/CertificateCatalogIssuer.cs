using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Core.Tls;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Issues certificates for the shared catalog.
/// </summary>
public static class CertificateCatalogIssuer
{
    /// <summary>
    /// Saves self-signed certificate material under the catalog directory.
    /// </summary>
    public static async Task<CertificateCatalogResult> IssueAsync(CertificateCatalogStore catalog, string directory,
        string name, IReadOnlyList<string> identities, int days, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ct.ThrowIfCancellationRequested();

        var title = name?.Trim() ?? string.Empty;
        if (title.Length is 0 or > CertificateCatalogStore.NameLength || title.Any(char.IsControl))
        {
            return new(CertificateCatalogOutcome.Invalid, "bad-certificate-name", "Enter a certificate name.");
        }

        var material = Issue(title, identities, days);
        if (material is null)
        {
            return new(CertificateCatalogOutcome.Invalid, "bad-certificate-identity", "Check the certificate names and validity period.");
        }

        var location = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        var chain = Path.Combine(location, "certificate.pem");
        var key = Path.Combine(location, "key.pem");
        var removeUnregistered = true;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(location);
            }
            else
            {
                Directory.CreateDirectory(location, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            await WriteAsync(chain, material.Chain, ct).ConfigureAwait(false);
            await WriteAsync(key, material.PrivateKey, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            removeUnregistered = false;
            var result = await catalog.AddAsync(title, chain, key, CancellationToken.None).ConfigureAwait(false);
            removeUnregistered = !result.IsOk;
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceError("{0}", ex);
            return new(CertificateCatalogOutcome.Invalid, "certificate-output-failed", "The certificate files could not be saved.");
        }
        finally
        {
            if (removeUnregistered && Directory.Exists(location))
            {
                RemoveFiles(location, chain, key);
            }
        }
    }

    private static CertificateMaterial? Issue(string name, IReadOnlyList<string> identities, int days)
    {
        try
        {
            return CertificateMaterial.Issue(name, identities, days, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            System.Diagnostics.Trace.TraceError("{0}", ex);
            return null;
        }
    }

    private static void RemoveFiles(string directory, string chain, string key)
    {
        try
        {
            File.Delete(chain);
            File.Delete(key);
            Directory.Delete(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("{0}", ex);
        }
    }

    private static async Task WriteAsync(string path, string value, CancellationToken ct)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(path, options);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(value), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
