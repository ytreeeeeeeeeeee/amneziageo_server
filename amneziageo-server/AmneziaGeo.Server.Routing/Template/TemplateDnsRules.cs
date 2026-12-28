using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;

namespace AmneziaGeo.Server.Routing.Template;

public static class TemplateDnsRules
{
    public const string Routing = "routing";
    public const string System = "system";
    public const string Linked = "linked";
    public const string Google = "google";
    public const string Cloudflare = "cloudflare";
    public const string Custom = "custom";

    public static TemplateRoutingDns? Keep(TemplateRoutingDns? dns, IReadOnlyList<string> entries)
    {
        if (dns?.Overrides is null)
        {
            return dns;
        }

        var named = entries.Select(TemplateList.Entry).OfType<string>()
            .Where(entry => TemplateList.Rule(entry)?.Kind is GeoRuleKind.Domain or GeoRuleKind.GeoSite)
            .ToHashSet(StringComparer.Ordinal);
        var kept = new Dictionary<string, TemplateDnsChoice>(StringComparer.Ordinal);
        foreach (var (key, choice) in dns.Overrides)
        {
            if (choice is not null && TemplateList.Entry(key) is { } entry && named.Contains(entry))
            {
                kept[entry] = choice;
            }
        }

        return dns with { Overrides = kept };
    }

    public static TemplateDnsChoice? Choice(TemplateRoutingDns? dns, string entry) =>
        dns?.Overrides?.GetValueOrDefault(TemplateList.Entry(entry) ?? entry) ?? dns?.Default;

    internal static string Source(TemplateDnsChoice? choice) => choice?.Mode switch
    {
        Linked => $"{Linked}:{choice.OutboundId}",
        Custom => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', Servers(choice))))),
        _ => choice?.Mode ?? Routing,
    };

    public static ClientFault? Check(TemplateRoutingDns? dns)
    {
        if (dns is null)
        {
            return null;
        }

        if (dns.Default is { } choice && !Valid(choice))
        {
            return new ClientFault("bad-dns", "the template has an invalid DNS source");
        }

        return dns.Overrides?.FirstOrDefault(pair => !Valid(pair.Value)).Key is { } entry
            ? new ClientFault("bad-dns", $"'{entry}' has an invalid DNS source")
            : null;
    }

    public static string[] Servers(TemplateDnsChoice choice) =>
        [.. (choice.Servers ?? [])
            .SelectMany(value => (value ?? "").Split([',', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static bool Valid(TemplateDnsChoice choice) => choice.Mode switch
    {
        Routing or System or Google or Cloudflare => true,
        Linked => choice.OutboundId is > 0,
        Custom => Servers(choice) is { Length: > 0 and <= DnsRules.MaxUpstreams } servers
            && servers.All(server => DnsRules.Server(server, out _)),
        _ => false,
    };
}
