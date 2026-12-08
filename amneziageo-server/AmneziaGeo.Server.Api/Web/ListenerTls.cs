using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace AmneziaGeo.Server.Api.Web;

/// <summary>
/// Applies the TLS certificate selected for a TCP listener.
/// </summary>
internal static class ListenerTls
{
    internal sealed record HandshakeCertificate(SelectedCertificate? Catalog, bool IsLegacyDefault);

    private static readonly ConditionalWeakTable<SslStream, HandshakeCertificate> Certificates = new();

    public static void Secure(ListenOptions listen, CertificateSelection? selection, int port,
        Func<string?, X509Certificate2?> legacyDefault, Func<string?, X509Certificate2?>? legacyNamed = null)
    {
        if (selection is null)
        {
            listen.UseHttps(https => https.ServerCertificateSelector = (_, name) => legacyNamed?.Invoke(name) ?? legacyDefault(name));
            return;
        }

        listen.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = context =>
            {
                var endpoint = context.Connection.LocalEndPoint as IPEndPoint ?? listen.EndPoint as IPEndPoint;
                var local = endpoint ?? new IPEndPoint(IPAddress.Any, port);
                var name = context.ClientHelloInfo.ServerName;
                var selected = default(SelectedCertificate);
                var isLegacyDefault = false;
                var options = selection.Resolve(TlsTransport.Tcp, local, name,
                    certificate =>
                    {
                        selected = certificate;
                        return new SslServerAuthenticationOptions { ServerCertificateContext = certificate.Context };
                    },
                    () =>
                    {
                        isLegacyDefault = true;
                        return Legacy(legacyDefault(name));
                    },
                    () => Legacy(legacyNamed?.Invoke(name)));
                if (options is null)
                {
                    throw new AuthenticationException("The listener has no TLS certificate for the requested name.");
                }

                Certificates.AddOrUpdate(context.SslStream, new HandshakeCertificate(selected, isLegacyDefault));
                return ValueTask.FromResult(options);
            },
        });
    }

    internal static HandshakeCertificate? Handshake(HttpContext context)
    {
        return context.Features.Get<ISslStreamFeature>()?.SslStream is { } stream
            && Certificates.TryGetValue(stream, out var identity) ? identity : null;
    }

    public static SelectedCertificate? Presented(HttpContext context, CertificateSelection? selection)
    {
        return selection is null ? null : Handshake(context)?.Catalog;
    }

    private static SslServerAuthenticationOptions? Legacy(X509Certificate2? certificate) =>
        certificate is null ? null : new() { ServerCertificate = certificate };
}
