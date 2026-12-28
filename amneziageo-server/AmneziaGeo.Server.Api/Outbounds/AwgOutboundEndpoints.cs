using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Api.Outbounds;

/// <summary>
/// The routes that create keys and import configurations for AmneziaWG outbounds.
/// </summary>
public static class AwgOutboundEndpoints
{
    /// <summary>
    /// Maps the routes that create keys and read AmneziaWG client configurations.
    /// </summary>
    public static RouteGroupBuilder MapAwgOutbounds(this RouteGroupBuilder routes)
    {
        routes.MapPost("/awg/keys", () =>
        {
            var pair = Curve25519.Create();

            return Results.Ok(new KeyPairResponse(pair.PrivateKey, pair.PublicKey));
        });
        routes.MapPost("/awg/import", async (AwgOutboundImportRequest request, OutboundAnswers answers, AppDbContext db, CancellationToken ct) =>
        {
            var name = (request.Name ?? string.Empty).Trim();
            var result = AwgOutboundImport.Read(request.Config, name);
            if (result.Outbound is not { } outbound)
            {
                return Results.Json(new { error = result.Fault!.Code, message = result.Fault.Message }, statusCode: 400);
            }

            if (name.Length == 0)
            {
                outbound = outbound with { Name = InterfaceNames.Suggest(outbound.Host,
                    await ImportNames.ReadAsync(db, ct).ConfigureAwait(false), "out0") };
            }

            if (OutboundRules.CheckName(outbound.Name) is { } invalid)
            {
                return Results.Json(new { error = invalid.Code, message = invalid.Message }, statusCode: 400);
            }
            if (await TunnelAddressConflicts.OutboundAsync(db, outbound, null, ct).ConfigureAwait(false) is { } conflict)
            {
                return OutboundEndpoints.AddressRefusal(conflict);
            }

            return Results.Ok((AwgOutboundResponse)answers.Outbound(outbound, null, true) with { SuggestedDns = result.SuggestedDns });
        });

        return routes;
    }
}
