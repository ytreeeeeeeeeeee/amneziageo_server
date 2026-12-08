using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text.Json;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace AmneziaGeo.Server.Updates.Host;

/// <summary>
/// Refreshes the certificate catalog of the updates service.
/// </summary>
internal sealed class HostCertificateCatalog : BackgroundService
{
    private readonly string _path;
    private readonly IReadOnlySet<int> _ports;
    private readonly HostCertificate _legacy;
    private readonly ILogger<HostCertificateCatalog> _logger;
    private readonly CertificateSelection _selection;
    private readonly HashSet<long> _failed = [];
    private readonly HashSet<long> _reported = [];
    private string? _manifestFault;

    /// <summary>
    /// ctor
    /// </summary>
    public HostCertificateCatalog(string path, IReadOnlySet<int> ports, HostCertificate legacy, ILogger<HostCertificateCatalog> logger)
    {
        _path = path;
        _ports = ports;
        _legacy = legacy;
        _logger = logger;
        _selection = new CertificateSelection(MaterialFault);
        Refresh();
    }

    /// <summary>
    /// Selects the certificate and chain for a connection.
    /// </summary>
    public ValueTask<SslServerAuthenticationOptions> Authenticate(TlsHandshakeCallbackContext context, IPEndPoint listener)
    {
        var local = context.Connection.LocalEndPoint as IPEndPoint ?? listener;
        var options = _selection.Resolve(TlsTransport.Tcp, local, context.ClientHelloInfo.ServerName,
            static identity => new SslServerAuthenticationOptions { ServerCertificateContext = identity.Context },
            () => new SslServerAuthenticationOptions { ServerCertificate = _legacy.Current() });

        return options is not null
            ? ValueTask.FromResult(options)
            : ValueTask.FromException<SslServerAuthenticationOptions>(new AuthenticationException("The assigned TLS certificate is unavailable."));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                Refresh();
                _manifestFault = null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                if (!string.Equals(_manifestFault, ex.Message, StringComparison.Ordinal))
                {
                    _manifestFault = ex.Message;
                    _logger.LogWarning(ex, "The updates TLS manifest could not be reloaded");
                }
            }
        }
    }

    private void Refresh()
    {
        var manifest = CertificateManifest.Read(_path);
        var bindings = manifest.Bindings.Where(binding => binding.Transport == TlsTransport.Tcp
            && (_ports.Contains(binding.Port) || _ports.Contains(0)));
        _failed.Clear();
        _selection.Update(bindings, manifest.Files);
        _reported.IntersectWith(_failed);
    }

    private void MaterialFault(Exception error, long certificateId)
    {
        _failed.Add(certificateId);
        if (_reported.Add(certificateId))
        {
            _logger.LogWarning(error, "The updates TLS certificate {CertificateId} could not be loaded", certificateId);
        }
    }
}
