using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Api.Web;

/// <summary>
/// Manages the panel certificate catalog.
/// </summary>
public static class CertificateCatalogEndpoints
{
    /// <summary>
    /// Maps the certificate and listener assignment routes.
    /// </summary>
    public static IEndpointRouteBuilder MapCertificateCatalog(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/panel/certificates").RequireScope(Scopes.ManageAccess).Recheck(ServiceChanges.Certificates);
        group.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:long}", ReadAsync);
        group.MapGet("/{id:long}/leaf.pem", (long id, [FromServices] CertificateCatalogStore store, ILoggerFactory logger, CancellationToken ct) =>
            ExportAsync(id, false, store, logger, ct));
        group.MapGet("/{id:long}/chain.pem", (long id, [FromServices] CertificateCatalogStore store, ILoggerFactory logger, CancellationToken ct) =>
            ExportAsync(id, true, store, logger, ct));
        group.MapPost("/", AddAsync);
        group.MapPost("/self-signed", IssueAsync);
        group.MapPut("/{id:long}", ReplaceAsync);
        group.MapDelete("/{id:long}", DeleteAsync);
        group.MapPost("/bindings", BindAsync);
        group.MapDelete("/bindings", UnbindAsync);
        return routes;
    }

    private static async Task<IResult> ListAsync([FromServices] CertificateCatalogStore store, CancellationToken ct)
    {
        var certificates = await store.ListAsync(ct).ConfigureAwait(false);
        var bindings = await store.BindingsAsync(ct).ConfigureAwait(false);
        return Results.Ok(new { Certificates = certificates, Bindings = bindings.Select(BindingOf).ToArray() });
    }

    private static async Task<IResult> ReadAsync(long id, [FromServices] CertificateCatalogStore store, ILoggerFactory logger, CancellationToken ct)
    {
        var item = await store.ReadAsync(id, ct).ConfigureAwait(false);
        if (item is null)
        {
            return Missing();
        }

        return WithChain(item.ChainPath, logger, chain => Results.Ok(new
        {
            Record = item,
            Certificates = chain.Select(CertificateDetails.Of).ToArray(),
        }));
    }

    private static async Task<IResult> ExportAsync(long id, bool all, CertificateCatalogStore store,
        ILoggerFactory logger, CancellationToken ct)
    {
        var item = await store.ReadAsync(id, ct).ConfigureAwait(false);
        if (item is null)
        {
            return Missing();
        }

        return WithChain(item.ChainPath, logger, chain =>
        {
            var pem = string.Join('\n', (all ? chain : chain.Take(1)).Select(certificate => certificate.ExportCertificatePem())) + "\n";
            return Results.File(Encoding.ASCII.GetBytes(pem), "application/x-pem-file",
                all ? $"certificate-{id}-chain.pem" : $"certificate-{id}.pem");
        });
    }

    private static async Task<IResult> AddAsync(HttpContext context, CertificateFilesRequest request,
        [FromServices] CertificateCatalogStore store, CancellationToken ct)
    {
        var result = await store.AddAsync(request.Name ?? "", request.ChainPath ?? "", KeyPath(request), ct).ConfigureAwait(false);
        return await ApplyAsync(context, result).ConfigureAwait(false);
    }

    private static async Task<IResult> ReplaceAsync(HttpContext context, long id, CertificateFilesRequest request,
        [FromServices] CertificateCatalogStore store, CancellationToken ct)
    {
        var result = await store.ReplaceAsync(id, request.Name ?? "", request.ChainPath ?? "", KeyPath(request), ct).ConfigureAwait(false);
        return await ApplyAsync(context, result).ConfigureAwait(false);
    }

    private static async Task<IResult> DeleteAsync(HttpContext context, long id, [FromServices] CertificateCatalogStore store, CancellationToken ct)
    {
        var result = await store.DeleteAsync(id, ct).ConfigureAwait(false);
        return await ApplyAsync(context, result).ConfigureAwait(false);
    }

    private static async Task<IResult> IssueAsync(CertificateIssueRequest request, AppDbContext db, [FromServices] CertificateCatalogStore store,
        CancellationToken ct)
    {
        var directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db.Database.GetDbConnection().DataSource))!,
            "tls-certificates");
        var result = await CertificateCatalogIssuer.IssueAsync(store, directory, request.Name ?? "", request.Identities ?? [],
            request.Days, ct).ConfigureAwait(false);
        return Answer(result);
    }

    private static async Task<IResult> BindAsync(HttpContext context, CertificateBindingRequest request,
        [FromServices] CertificateCatalogStore store, CancellationToken ct)
    {
        if (BindingOf(request) is not { } binding)
        {
            return BadBinding();
        }

        var result = await store.BindAsync(binding, ct, request.ExpectedCertificateId).ConfigureAwait(false);
        return await ApplyAsync(context, result).ConfigureAwait(false);
    }

    private static async Task<IResult> UnbindAsync(HttpContext context, [FromBody] CertificateBindingRequest request,
        [FromServices] CertificateCatalogStore store, CancellationToken ct)
    {
        if (BindingOf(request) is not { } binding)
        {
            return BadBinding();
        }

        var result = await store.UnbindAsync(binding, ct).ConfigureAwait(false);
        return await ApplyAsync(context, result).ConfigureAwait(false);
    }

    private static IResult WithChain(string path, ILoggerFactory logger, Func<X509Certificate2Collection, IResult> answer)
    {
        var chain = new X509Certificate2Collection();
        try
        {
            chain.ImportFromPem(WebCertificate.Read(path));
            return chain.Count > 0 ? answer(chain) : Unreadable();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or AsnContentException or ArgumentException)
        {
            logger.CreateLogger(typeof(CertificateCatalogEndpoints)).LogWarning(ex, "The catalog certificate could not be read");
            return Unreadable();
        }
        finally
        {
            foreach (var certificate in chain)
            {
                certificate.Dispose();
            }
        }
    }

    private static async Task<IResult> ApplyAsync(HttpContext context, CertificateCatalogResult result)
    {
        if (result.IsOk && context.RequestServices.GetService<CertificateCatalogRefresh>() is { } refresh)
        {
            try
            {
                await refresh.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var logger = context.RequestServices.GetRequiredService<ILoggerFactory>();
                logger.CreateLogger(typeof(CertificateCatalogEndpoints)).LogWarning(ex, "The TLS certificate catalog could not be refreshed");
            }
        }

        return Answer(result);
    }

    private static IResult Answer(CertificateCatalogResult result)
    {
        var bindings = result.Bindings?.Select(BindingOf).ToArray() ?? [];
        return result.Outcome switch
        {
            CertificateCatalogOutcome.Ok => Results.Ok(new { result.Record, Bindings = bindings }),
            CertificateCatalogOutcome.Missing => Results.NotFound(new Failure(result.Code, result.Message)),
            CertificateCatalogOutcome.Conflict => Results.Conflict(new { Error = result.Code, result.Message, Bindings = bindings }),
            _ => Results.BadRequest(new Failure(result.Code, result.Message)),
        };
    }

    private static string KeyPath(CertificateFilesRequest request) =>
        string.IsNullOrEmpty(request.KeyPath) ? request.ChainPath ?? "" : request.KeyPath;

    private static CertificateBinding? BindingOf(CertificateBindingRequest request)
    {
        var transport = request.Transport switch { "tcp" => TlsTransport.Tcp, "quic" => TlsTransport.Udp, _ => (TlsTransport?)null };
        return transport is { } value
            ? new CertificateBinding(request.CertificateId, value, request.Address ?? "*", request.Port, request.ServerName ?? "")
            : null;
    }

    private static CertificateBindingRequest BindingOf(CertificateBinding binding) => new(binding.CertificateId,
        binding.Transport == TlsTransport.Tcp ? "tcp" : "quic", binding.Address, binding.Port, binding.ServerName);

    private static IResult BadBinding() => Results.BadRequest(new Failure("bad-certificate-binding", "Enter a TLS transport."));

    private static IResult Missing() => Results.NotFound(new Failure("unknown-certificate", "The certificate was not found."));

    private static IResult Unreadable() => Results.Json(new Failure("certificate-unreadable", "The catalog certificate could not be read."),
        statusCode: StatusCodes.Status503ServiceUnavailable);

    private sealed record CertificateFilesRequest(string? Name, string? ChainPath, string? KeyPath);
    private sealed record CertificateIssueRequest(string? Name, IReadOnlyList<string>? Identities, int Days);
    private sealed record CertificateBindingRequest(long CertificateId, string? Transport, string? Address, int Port,
        string? ServerName, long? ExpectedCertificateId = null);
}
