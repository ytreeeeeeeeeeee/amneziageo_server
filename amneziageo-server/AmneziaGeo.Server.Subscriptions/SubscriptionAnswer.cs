using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace AmneziaGeo.Server.Subscriptions;

/// <summary>
/// The configuration a device asks to hold.
/// </summary>
public sealed record HoldRequest(string? Key);

/// <summary>
/// Until when a device holds a configuration, in unix seconds.
/// </summary>
public sealed record HoldBody(long Until);

/// <summary>
/// Why a device is not let in and since when another one holds the configuration, in unix seconds.
/// </summary>
public sealed record BusyBody(string Error, string Message, long Since);

/// <summary>
/// Answers the clients that read a subscription and names where they read it.
/// </summary>
public static class SubscriptionAnswer
{
    /// <summary>
    /// The header a device names itself in.
    /// </summary>
    public const string DeviceHeader = "X-Hwid";

    /// <summary>
    /// The header that marks the answer of an AmneziaGeo panel with the format of the answer.
    /// </summary>
    public const string MarkHeader = "X-AmneziaGeo-Subscription";

    private const string MarkFormat = "1";

    private const string HoldTail = "/hold";

    private const int MaxDevice = 128;

    private const int PlainPort = 80;

    private const int SecurePort = 443;

    private const int RevisionLength = 32;

    /// <summary>
    /// Returns the subscription a path asks for, null for a path outside the subscriptions.
    /// </summary>
    public static string? Asked(PathString path, SubscriptionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var text = path.Value ?? string.Empty;
        var prefix = settings.Prefix;
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var id = text[prefix.Length..];

        return ClientRules.IsSubscription(id) ? id : null;
    }

    /// <summary>
    /// Returns the configuration a path asks for, the subscription it belongs to and the identifier of the
    /// configuration, null for a path that names no configuration.
    /// </summary>
    public static (string Subscription, string Config)? AskedConfig(PathString path, SubscriptionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var text = path.Value ?? string.Empty;
        var prefix = settings.Prefix;
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = text[prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return parts.Length == 2
            && ClientRules.IsSubscription(parts[0])
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var config)
            && config > 0
                ? (parts[0], parts[1])
                : null;
    }

    /// <summary>
    /// Returns the subscription a hold is asked of, null for a path that is not one.
    /// </summary>
    public static string? AskedHold(PathString path, SubscriptionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var text = path.Value ?? string.Empty;

        return text.EndsWith(HoldTail, StringComparison.Ordinal)
            ? Asked(new PathString(text[..^HoldTail.Length]), settings)
            : null;
    }

    /// <summary>
    /// Writes the subscription or the hold a request asks for, 404 when no client carries it.
    /// </summary>
    public static async Task WriteAsync(HttpContext context, SubscriptionSettings settings, IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(scopes);

        if (AskedHold(context.Request.Path, settings) is { } holding)
        {
            await HoldAsync(context, settings, scopes, holding).ConfigureAwait(false);

            return;
        }

        if (AskedConfig(context.Request.Path, settings) is { } one)
        {
            await WriteConfigAsync(context, settings, scopes, one.Subscription, one.Config).ConfigureAwait(false);

            return;
        }

        var id = Asked(context.Request.Path, settings);
        if (id is not null && settings.IsEnabled && HttpMethods.IsHead(context.Request.Method) && Named(context, settings.Domains))
        {
            await WatchAsync(context, id, settings, scopes).ConfigureAwait(false);
            return;
        }

        if (id is null || !HttpMethods.IsGet(context.Request.Method) || !Named(context, settings.Domains))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        using var scope = scopes.CreateScope();
        var feed = await scope.ServiceProvider.GetRequiredService<ISubscriptionSource>()
            .ReadAsync(id, context.Request.Host.Host, context.RequestAborted)
            .ConfigureAwait(false);
        if (feed is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        var page = WantsPage(context.Request.Headers.Accept)
            ? scope.ServiceProvider.GetService<SubscriptionPage>()?.Text(View(feed, settings, id, context.Request.Host.Host)) ?? string.Empty
            : string.Empty;
        if (page.Length > 0)
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.Vary = "Accept";
            headers.ContentSecurityPolicy = SubscriptionPage.Policy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(page, context.RequestAborted).ConfigureAwait(false);

            return;
        }

        await WriteNativeFeedAsync(context, feed.Body, settings, feed.Usage).ConfigureAwait(false);
    }

    private static async Task WatchAsync(
        HttpContext context,
        string id,
        SubscriptionSettings settings,
        IServiceScopeFactory scopes)
    {
        var changes = FindChanges(scopes);
        if (changes is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await changes.WatchAsync(context, ReadAsync).ConfigureAwait(false);

        async Task<string?> ReadAsync(CancellationToken ct)
        {
            using var scope = scopes.CreateScope();
            var source = scope.ServiceProvider.GetRequiredService<ISubscriptionSource>();
            var host = context.Request.Host.Host;
            return await source.RevisionAsync(id, host, settings, ct).ConfigureAwait(false);
        }
    }

    private static SubscriptionChanges? FindChanges(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<SubscriptionChanges>();
    }

    internal static void WriteRevision(HttpContext context, string revision)
    {
        var headers = context.Response.Headers;
        headers.ETag = "\"" + revision + "\"";
        headers[MarkHeader] = MarkFormat;
        headers.Vary = "Accept";
    }

    /// <summary>
    /// Writes a native subscription feed.
    /// </summary>
    public static Task WriteNativeFeedAsync(HttpContext context, string body, SubscriptionSettings settings, string? usage = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);

        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        var revision = Revision(body);
        WriteRevision(context, revision);
        headers["Profile-Update-Interval"] = settings.UpdateHours.ToString(CultureInfo.InvariantCulture);
        if (usage is not null)
        {
            headers["Subscription-Userinfo"] = usage;
        }

        if (settings.Title.Length > 0)
        {
            headers["Profile-Title"] = ClientFeed.Title(settings.Title);
        }

        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>
    /// Serves a published configuration and its revision.
    /// </summary>
    public static Task WritePublishedConfigAsync(HttpContext context, SubscriptionSettings settings, IServiceScopeFactory scopes)
    {
        if (AskedConfig(context.Request.Path, settings) is not { } item)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return WriteConfigAsync(context, settings, scopes, item.Subscription, item.Config, includeRevision: true);
    }

    private static async Task WriteConfigAsync(
        HttpContext context,
        SubscriptionSettings settings,
        IServiceScopeFactory scopes,
        string id,
        string config,
        bool includeRevision = false)
    {
        if (!HttpMethods.IsGet(context.Request.Method) || !Named(context, settings.Domains))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        using var scope = scopes.CreateScope();
        var feed = await scope.ServiceProvider.GetRequiredService<ISubscriptionSource>()
            .ReadAsync(id, context.Request.Host.Host, context.RequestAborted)
            .ConfigureAwait(false);
        var sheet = feed?.Sheets.FirstOrDefault(one => string.Equals(one.MemberId.ToString(CultureInfo.InvariantCulture), config, StringComparison.Ordinal));
        if (sheet is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        await WriteConfigLinkAsync(context, sheet.Link, includeRevision).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a published configuration link.
    /// </summary>
    public static Task WriteConfigLinkAsync(HttpContext context, string link, bool includeRevision)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(link);

        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.Vary = "Accept";
        headers[MarkHeader] = MarkFormat;
        if (includeRevision)
        {
            headers.ETag = "\"" + ConfigRevision(link) + "\"";
        }

        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(link, context.RequestAborted);
    }

    /// <summary>
    /// Returns whether a request takes the page of the subscription: a browser names it among what it takes, an
    /// application does not.
    /// </summary>
    public static bool WantsPage(StringValues accept)
    {
        return MediaTypeHeaderValue.TryParseList(accept, out var kinds)
            && kinds.Any(kind => kind.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && kind.Quality is null or > 0);
    }

    /// <summary>
    /// Returns what the page of a subscription shows, titled by the host it is read at while the subscriptions carry
    /// no title.
    /// </summary>
    public static SubscriptionView View(ClientFeed feed, SubscriptionSettings settings, string id, string host)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(host);

        return new SubscriptionView(
            settings.Title.Length > 0 ? settings.Title : host,
            id,
            settings.UpdateHours,
            feed.Upload,
            feed.Download,
            feed.Total,
            feed.Sheets);
    }

    /// <summary>
    /// Returns the address a client of an endpoint reads its subscription at, empty when the subscriptions are off or
    /// the client carries none.
    /// </summary>
    public static string Address(
        SubscriptionSettings settings,
        PanelSettings panel,
        bool panelSecure,
        string host,
        ServerConfig endpoint,
        string id,
        CertificateSelection? selection = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(id);

        if (!settings.IsEnabled || id.Length == 0)
        {
            return string.Empty;
        }

        if (!settings.Separate)
        {
            var named = Name(settings, panel, endpoint.Host.Length > 0 ? endpoint.Host : host);

            return "https://" + Bracketed(named) + Port(ConfigServices.Port(endpoint), SecurePort) + settings.Prefix + id;
        }

        var secure = panelSecure || (settings.Port != panel.Port && settings.Certificate.Length > 0)
            || selection?.Has(TlsTransport.Tcp, new IPEndPoint(IPAddress.Any, settings.Port)) == true;

        return (secure ? "https://" : "http://")
            + Bracketed(Name(settings, panel, host))
            + Port(settings.Port, secure ? SecurePort : PlainPort)
            + settings.Prefix
            + id;
    }

    /// <summary>
    /// Returns the mark of what a subscription hands out.
    /// </summary>
    public static string Revision(string body)
    {
        ArgumentNullException.ThrowIfNull(body);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..RevisionLength];
    }

    /// <summary>
    /// Returns the revision of a configuration link.
    /// </summary>
    public static string ConfigRevision(string link) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(link)));

    private static async Task HoldAsync(HttpContext context, SubscriptionSettings settings, IServiceScopeFactory scopes, string id)
    {
        var taking = HttpMethods.IsPost(context.Request.Method);
        if ((!taking && !HttpMethods.IsDelete(context.Request.Method)) || !Named(context, settings.Domains))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        var device = context.Request.Headers[DeviceHeader].ToString().Trim();
        if (device.Length is 0 or > MaxDevice)
        {
            await RefuseAsync(context, "no-device", $"the request names no device in {DeviceHeader}").ConfigureAwait(false);

            return;
        }

        var key = await KeyAsync(context).ConfigureAwait(false);
        if (key is null)
        {
            await RefuseAsync(context, "bad-key", "the body names no public key of a configuration").ConfigureAwait(false);

            return;
        }

        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var allowed = await services.GetRequiredService<ISubscriptionSource>()
            .HasKeyAsync(id, key, context.RequestAborted).ConfigureAwait(false);
        if (!allowed)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        var holds = services.GetRequiredService<DeviceHolds>();
        if (!taking)
        {
            holds.Drop(key, device);
            context.Response.StatusCode = StatusCodes.Status204NoContent;

            return;
        }

        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var answer = holds.Take(key, device, now);
        if (answer.IsHeld)
        {
            await context.Response.WriteAsJsonAsync(new HoldBody(answer.Until.ToUnixTimeSeconds()), context.RequestAborted)
                .ConfigureAwait(false);

            return;
        }

        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response
            .WriteAsJsonAsync(new BusyBody("config-busy", Busy(context), answer.Since.ToUnixTimeSeconds()), context.RequestAborted)
            .ConfigureAwait(false);
    }

    private static async Task<string?> KeyAsync(HttpContext context)
    {
        try
        {
            var body = await context.Request.ReadFromJsonAsync<HoldRequest>(context.RequestAborted).ConfigureAwait(false);
            var key = body?.Key?.Trim();

            return Curve25519.IsKey(key) ? key : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Task RefuseAsync(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;

        return context.Response.WriteAsJsonAsync(new { error = code, message }, context.RequestAborted);
    }

    private static string Busy(HttpContext context) =>
        context.Request.Headers.AcceptLanguage.ToString().StartsWith("ru", StringComparison.OrdinalIgnoreCase)
            ? "Этот конфиг уже подключён на другом устройстве"
            : "This configuration is already connected on another device";

    /// <summary>
    /// Returns the host a subscription address names: the first domain of the subscriptions, then of the panel, then
    /// the host given.
    /// </summary>
    public static string Name(SubscriptionSettings settings, PanelSettings panel, string host)
    {
        if (settings.Domains.Count > 0)
        {
            return settings.Domains[0];
        }

        return panel.Domains.Count > 0 ? panel.Domains[0] : host;
    }

    private static string Port(int port, int usual) =>
        port == usual ? string.Empty : ":" + port.ToString(CultureInfo.InvariantCulture);

    private static string Bracketed(string host) =>
        !host.StartsWith('[') && IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? "[" + host + "]"
            : host;

    private static bool Named(HttpContext context, IReadOnlyList<string> domains)
    {
        if (domains.Count == 0)
        {
            return true;
        }

        foreach (var domain in domains)
        {
            if (string.Equals(context.Request.Host.Host, domain, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var caller = context.Connection.RemoteIpAddress;

        return caller is not null && IPAddress.IsLoopback(caller);
    }
}
