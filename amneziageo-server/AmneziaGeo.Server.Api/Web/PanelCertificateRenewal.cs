using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Web;

internal enum CertificateRenewalStatus
{
    Unavailable,
    Busy,
    Failed,
    Unreadable,
    Unchanged,
    Renewed,
}

internal sealed class PanelCertificateRenewal
{
    private static readonly string[] CertbotPaths = ["/usr/bin/certbot", "/usr/local/bin/certbot", "/snap/bin/certbot"];
    private readonly SemaphoreSlim _renewing = new(1, 1);
    private readonly IHostCommands _commands;
    private readonly string _root;
    private readonly string? _executable;

    /// <summary>
    /// ctor
    /// </summary>
    public PanelCertificateRenewal() : this(new HostCommands(limit: TimeSpan.FromMinutes(2)), "/etc/letsencrypt",
        HostCanRenew() ? Array.Find(CertbotPaths, File.Exists) : null)
    {
    }

    /// <summary>
    /// ctor
    /// </summary>
    internal PanelCertificateRenewal(IHostCommands commands, string root, string? executable)
    {
        _commands = commands;
        _root = root;
        _executable = executable;
    }

    internal static CertificateFiles? Files(WebCertificate? certificate) =>
        certificate is { ChainPath.Length: > 0, KeyPath.Length: > 0 } ? new(certificate.ChainPath, certificate.KeyPath) : null;

    internal bool CanRenew(CertificateFiles? files, X509Certificate? expected, ILogger logger)
    {
        try
        {
            using var current = ReadCertificate(files);
            return current is not null && Matches(current, expected) && Lineage(files!, current) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning(ex, "The panel certificate renewal files could not be read");
            return false;
        }
    }

    internal Task<CertificateRenewalStatus> RenewAsync(PanelCertificates certificates, ILogger logger, CancellationToken ct) =>
        RenewAsync(Files(certificates.Running), null, logger, ct);

    internal async Task<CertificateRenewalStatus> RenewAsync(CertificateFiles? files, X509Certificate? expected, ILogger logger, CancellationToken ct)
    {
        if (!await _renewing.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return CertificateRenewalStatus.Busy;
        }

        try
        {
            using var current = ReadCertificate(files);
            if (_executable is null || current is null || !Matches(current, expected) || Lineage(files!, current) is not { } name)
            {
                return CertificateRenewalStatus.Unavailable;
            }

            var before = current.GetCertHashString(HashAlgorithmName.SHA256);
            var result = await _commands.RunAsync(_executable,
                ["renew", "--non-interactive", "--no-directory-hooks", "--config-dir", _root, "--cert-name", name],
                null, CancellationToken.None).ConfigureAwait(false);
            if (!result.IsOk)
            {
                logger.LogWarning("Certbot exited with code {ExitCode}", result.Code);
                return CertificateRenewalStatus.Failed;
            }

            using var renewed = ReadCertificate(files);
            var after = renewed?.GetCertHashString(HashAlgorithmName.SHA256);
            return before == after ? CertificateRenewalStatus.Unchanged : CertificateRenewalStatus.Renewed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning(ex, "The panel certificate could not be read");
            return CertificateRenewalStatus.Unreadable;
        }
        catch (HostNetworkException ex)
        {
            logger.LogWarning(ex, "Certbot did not complete");
            return CertificateRenewalStatus.Failed;
        }
        finally
        {
            _renewing.Release();
        }
    }

    private X509Certificate2? ReadCertificate(CertificateFiles? files) => _executable is null || files is null
        ? null : X509Certificate2.CreateFromPem(WebCertificate.Read(files.ChainPath), WebCertificate.Read(files.KeyPath));

    private static bool Matches(X509Certificate2 current, X509Certificate? expected) =>
        expected is null || current.RawData.AsSpan().SequenceEqual(expected.GetRawCertData());

    private string? Lineage(CertificateFiles files, X509Certificate2 certificate)
    {
        var path = Path.GetFullPath(files.ChainPath);
        var name = Path.GetFileName(Path.GetDirectoryName(path));
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetterOrDigit(name[0])
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            return null;
        }

        var live = Path.Combine(_root, "live", name);
        var key = Path.GetFullPath(files.KeyPath);
        var config = Path.Combine(_root, "renewal", name + ".conf");
        if (path != Path.Combine(live, "fullchain.pem") || key != Path.Combine(live, "privkey.pem")
            || !File.Exists(config) || !NamesFiles(config, path, key))
        {
            return null;
        }

        var issuer = certificate.IssuerName;
        return issuer.EnumerateRelativeDistinguishedNames().Any(part => !part.HasMultipleElements
            && part.GetSingleElementType().Value == "2.5.4.10" && part.GetSingleElementValue() == "Let's Encrypt") ? name : null;
    }

    private static bool NamesFiles(string config, string chain, string key)
    {
        var entries = WebCertificate.Read(config).Split('\n', StringSplitOptions.TrimEntries)
            .TakeWhile(line => !line.StartsWith('['))
            .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(fields => fields.Length == 2)
            .ToArray();
        return entries.Any(fields => fields[0] == "fullchain" && fields[1] == chain)
            && entries.Any(fields => fields[0] == "privkey" && fields[1] == key);
    }

    private static bool HostCanRenew() => OperatingSystem.IsLinux() && Environment.IsPrivilegedProcess
        && !string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase)
        && !File.Exists("/.dockerenv") && !File.Exists("/run/.containerenv");
}
