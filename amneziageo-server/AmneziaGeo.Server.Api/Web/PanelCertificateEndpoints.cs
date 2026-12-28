using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace AmneziaGeo.Server.Api.Web;

/// <summary>
/// Exposes the public certificate of the running panel.
/// </summary>
public static class PanelCertificateEndpoints
{
    /// <summary>
    /// Maps certificate inspection and export routes.
    /// </summary>
    public static IEndpointRouteBuilder MapPanelCertificates(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/panel/certificate").RequireScope(Scopes.ManageAccess);
        group.MapGet("/", (HttpContext context, PanelCertificates certificates, PanelCertificateRenewal renewal, ILoggerFactory loggers) =>
            Answer(context, certificates, loggers, false, false, renewal));
        group.MapGet("/leaf.pem", (HttpContext context, PanelCertificates certificates, ILoggerFactory loggers) =>
            Answer(context, certificates, loggers, true, false));
        group.MapGet("/chain.pem", (HttpContext context, PanelCertificates certificates, ILoggerFactory loggers) =>
            Answer(context, certificates, loggers, true, true));
        group.MapPost("/renew", RenewAsync).Recheck(ServiceChanges.PanelCertificate);
        return routes;
    }

    private static IResult Answer(HttpContext context, PanelCertificates certificates, ILoggerFactory loggers, bool download, bool chain, PanelCertificateRenewal? renewal = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            var active = ActiveCertificate(context, certificates);
            var pems = active.Chain;
            if (!download)
            {
                var details = PanelCertificates.Read(pems);
                var canRenew = details.Enabled && renewal?.CanRenew(active.Files, active.Leaf,
                    loggers.CreateLogger(typeof(PanelCertificateEndpoints))) == true;
                return Results.Ok(details with { CanRenew = canRenew });
            }

            if (pems.Count == 0)
            {
                return Results.NotFound(new Failure("certificate-missing", "The panel has no configured TLS certificate."));
            }
            var text = string.Join('\n', chain ? pems : pems.Take(1)) + "\n";
            return Results.File(Encoding.ASCII.GetBytes(text), "application/x-pem-file",
                chain ? "panel-chain.pem" : "panel-certificate.pem");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or AsnContentException or ArgumentException)
        {
            loggers.CreateLogger(typeof(PanelCertificateEndpoints)).LogWarning(ex, "The panel certificate could not be read");
            return Results.Json(new Failure("certificate-unreadable", "The panel certificate could not be read."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> RenewAsync(HttpContext context, PanelCertificates certificates,
        PanelCertificateRenewal renewal, ILoggerFactory loggers, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var logger = loggers.CreateLogger(typeof(PanelCertificateEndpoints));
        var result = await RenewActiveAsync(context, certificates, renewal, logger, ct).ConfigureAwait(false);
        return result switch
        {
            CertificateRenewalStatus.Renewed => Results.Ok(new { Renewed = true }),
            CertificateRenewalStatus.Unchanged => Results.Ok(new { Renewed = false }),
            CertificateRenewalStatus.Busy => Results.Conflict(new Failure("certificate-renewing", "Certificate renewal is in progress.")),
            CertificateRenewalStatus.Unavailable => Results.Conflict(new Failure("certificate-renewal-unavailable", "The panel certificate cannot be renewed by Certbot on this host.")),
            CertificateRenewalStatus.Unreadable => Results.Json(new Failure("certificate-unreadable", "The panel certificate could not be read."), statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Json(new Failure("certificate-renewal-failed", "Certbot could not renew the panel certificate."), statusCode: StatusCodes.Status503ServiceUnavailable),
        };
    }

    private static async Task<CertificateRenewalStatus> RenewActiveAsync(HttpContext context, PanelCertificates certificates,
        PanelCertificateRenewal renewal, ILogger logger, CancellationToken ct)
    {
        try
        {
            var active = ActiveCertificate(context, certificates);
            return await renewal.RenewAsync(active.Files, active.Leaf, logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning(ex, "The panel certificate could not be read");
            return CertificateRenewalStatus.Unreadable;
        }
    }

    private static ActiveIdentity ActiveCertificate(HttpContext context, PanelCertificates certificates)
    {
        var served = context.Features.Get<ISslStreamFeature>()?.SslStream.LocalCertificate;
        var handshake = ListenerTls.Handshake(context);
        if (handshake?.Catalog is { } selected)
        {
            return new ActiveIdentity(selected.PublicChain, ActiveCatalogFiles(context, selected), selected.Certificate);
        }

        if (served is null)
        {
            return new ActiveIdentity(certificates.PublicChain(), PanelCertificateRenewal.Files(certificates.Running), null);
        }

        if (handshake is null or { IsLegacyDefault: true } && certificates.Running is { } legacy)
        {
            var chain = legacy.PublicChain();
            if (chain.Count > 0)
            {
                using var leaf = X509Certificate2.CreateFromPem(chain[0]);
                if (leaf.RawData.AsSpan().SequenceEqual(served.GetRawCertData()))
                {
                    return new ActiveIdentity(chain, PanelCertificateRenewal.Files(legacy), served);
                }
            }
        }

        return new ActiveIdentity([PemEncoding.WriteString("CERTIFICATE", served.GetRawCertData())], null, served);
    }

    private static CertificateFiles? ActiveCatalogFiles(HttpContext context, SelectedCertificate selected)
    {
        var selection = context.RequestServices.GetService<CertificateSelection>();
        if (selection is null || context.Connection.LocalIpAddress is not { } address)
        {
            return null;
        }

        var local = new IPEndPoint(address, context.Connection.LocalPort);
        var name = context.Features.Get<ITlsHandshakeFeature>()?.HostName;
        var current = selection.Find(TlsTransport.Tcp, local, name, defaultBinding: false)
            ?? selection.Find(TlsTransport.Tcp, local, name, defaultBinding: true);
        return ReferenceEquals(current, selected)
            ? selection.Assignments().FirstOrDefault(candidate => ReferenceEquals(candidate.Certificate, selected))?.Files
            : null;
    }

    private sealed record ActiveIdentity(IReadOnlyList<string> Chain, CertificateFiles? Files, X509Certificate? Leaf);
}
