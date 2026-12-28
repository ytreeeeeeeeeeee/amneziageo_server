using System.Security.Cryptography;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Geo.Files;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Net.Http.Headers;

namespace AmneziaGeo.Server.Api.Services;

internal static class GeoDelivery
{
    internal const string Path = "/api/geo-data";

    private const string Project = "https://raw.githubusercontent.com/bor-project/amneziageo-geo/release/";

    internal static bool IsPath(PathString path) => path == $"{Path}/geoip.dat" || path == $"{Path}/geosite.dat";

    internal static string? Address(HttpRequest request, GeoSource source, bool inside = false) =>
        (request.IsHttps || inside && source.Sha256.Length == 64) && request.Host.HasValue && ProjectSource(source, source.Kind)
            ? UriHelper.BuildAbsolute(request.Scheme, request.Host, request.PathBase, new PathString($"{Path}/{source.Kind}.dat"))
            : null;

    internal static async Task WriteAsync(HttpContext context, IServiceProvider services)
    {
        var path = context.Request.Path.Value;
        var kind = path == $"{Path}/{GeoKind.Ip}.dat" ? GeoKind.Ip : GeoKind.Site;
        var ct = context.RequestAborted;
        var store = services.GetRequiredService<GeoStore>();
        var all = await store.ListAsync(ct).ConfigureAwait(false);
        var source = all.FirstOrDefault(one => one.IsEnabled && ProjectSource(one, kind));
        if (source is null || source.Sha256.Length != 64
            || services.GetRequiredService<IGeoFileStore>().OpenRead(source.Name) is not { } file)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await using var opened = file.ConfigureAwait(false);
        if (!file.CanSeek || file.Length != source.Size
            || !string.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)), source.Sha256, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        file.Position = 0;
        var tag = new EntityTagHeaderValue($"\"{source.Sha256}\"");
        await Results.Stream(file, "application/octet-stream", lastModified: source.UpdatedUtc, entityTag: tag)
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    private static bool ProjectSource(GeoSource source, string kind) =>
        source.Kind == kind && GeoKind.Known(kind)
        && string.Equals(source.Url, $"{Project}{kind}.dat", StringComparison.OrdinalIgnoreCase);
}
