using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Outbound;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record TunnelAddressConflict(string Name, string Range, string OtherName, string OtherRange)
{
    public const string Error = "tunnel-address-conflict";

    public string Describe() => $"'{Name}' ({Range}) overlaps '{OtherName}' ({OtherRange})";
}

public static class TunnelAddressConflicts
{
    private static readonly char[] Separators = [',', ' ', '\t', '\r', '\n'];

    private sealed record Owner(string Name, string Address);

    public static async Task<IReadOnlyList<TunnelAddressConflict>> ListAsync(AppDbContext db, CancellationToken ct)
    {
        var links = await LinksAsync(db, ct).ConfigureAwait(false);
        var interfaces = await InterfacesAsync(db, ct).ConfigureAwait(false);
        var clients = await ClientsAsync(db, ct).ConfigureAwait(false);
        return
        [
            .. links.SelectMany(one => Matches(one.Name, Ranges(one.Address), interfaces, sameAddress: true)),
            .. links.SelectMany(one => Matches(one.Name, Ranges(one.Address), clients, sameAddress: false)),
        ];
    }

    internal static async Task<IReadOnlyList<string>> HeldAsync(AppDbContext db, CancellationToken ct)
    {
        var links = await LinksAsync(db, ct).ConfigureAwait(false);
        return [.. links.SelectMany(one => Parts(one.Address))];
    }

    public static async Task<TunnelAddressConflict?> OutboundAsync(
        AppDbContext db, OutboundConfig draft, OutboundConfig? previous, CancellationToken ct)
    {
        if (draft is not AwgOutboundConfig { IsEnabled: true } awg)
        {
            return null;
        }

        var added = Added(AwgOutboundDevice.Hosts(awg.Address),
            previous is AwgOutboundConfig { IsEnabled: true } old ? AwgOutboundDevice.Hosts(old.Address) : []);
        if (added.Length == 0)
        {
            return null;
        }

        var interfaces = await InterfacesAsync(db, ct).ConfigureAwait(false);
        var conflict = Matches(draft.Name, added, interfaces, sameAddress: true).FirstOrDefault();
        if (conflict is not null)
        {
            return conflict;
        }

        var clients = await ClientsAsync(db, ct).ConfigureAwait(false);
        return Matches(draft.Name, added, clients, sameAddress: false).FirstOrDefault();
    }

    internal static async Task<TunnelAddressConflict?> ClientAsync(
        AppDbContext db, TunnelClient draft, TunnelClient? previous, CancellationToken ct)
    {
        if (!draft.IsEnabled)
        {
            return null;
        }

        var added = Added(draft.Address, previous is { IsEnabled: true } && previous.ConfigId == draft.ConfigId ? previous.Address : []);
        if (added.Length == 0 || !await db.Configs.AnyAsync(one => one.Id == draft.ConfigId && one.IsEnabled, ct).ConfigureAwait(false))
        {
            return null;
        }

        var links = await LinksAsync(db, ct).ConfigureAwait(false);
        return AgainstLinks(draft.Name, added, links);
    }

    public static async Task<TunnelAddressConflict?> InterfaceAsync(
        AppDbContext db, ServerConfig draft, ServerConfig? previous, CancellationToken ct)
    {
        if (!draft.IsEnabled)
        {
            return null;
        }

        var added = Added(draft.Address, previous is { IsEnabled: true } ? previous.Address : []);
        if (added.Length == 0 && (draft.Id <= 0 || previous is { IsEnabled: true }))
        {
            return null;
        }

        var links = await LinksAsync(db, ct).ConfigureAwait(false);
        var conflict = Matches(draft.Name, added, links, sameAddress: true).FirstOrDefault();
        if (conflict is not null || draft.Id <= 0 || previous is { IsEnabled: true })
        {
            return conflict;
        }

        var clients = await db.Clients.AsNoTracking().Where(one => one.ConfigId == draft.Id && one.IsEnabled)
            .OrderBy(one => one.Id).Select(one => new Owner(one.Name, one.Address)).ToArrayAsync(ct).ConfigureAwait(false);
        return clients.Select(one => AgainstLinks(one.Name, Ranges(one.Address), links)).FirstOrDefault(one => one is not null);
    }

    private static TunnelAddressConflict? AgainstLinks(string name, IEnumerable<AwgAllowedIp> added, IEnumerable<Owner> links)
    {
        foreach (var range in added)
        {
            foreach (var link in links)
            {
                foreach (var point in Ranges(link.Address))
                {
                    if (ClientPool.Inside(range, point.Address))
                    {
                        return new(name, range.ToString(), link.Name, point.ToString());
                    }
                }
            }
        }

        return null;
    }

    private static IEnumerable<TunnelAddressConflict> Matches(
        string name, IEnumerable<AwgAllowedIp> points, IEnumerable<Owner> others, bool sameAddress)
    {
        var local = points.ToArray();
        foreach (var other in others)
        {
            foreach (var range in Ranges(other.Address))
            {
                foreach (var point in local)
                {
                    if (sameAddress ? point.Address.Equals(range.Address) : ClientPool.Inside(range, point.Address))
                    {
                        yield return new(name, point.ToString(), other.Name, range.ToString());
                    }
                }
            }
        }
    }

    private static Task<Owner[]> LinksAsync(AppDbContext db, CancellationToken ct) =>
        db.Outbounds.OfType<AwgOutboundEntity>().AsNoTracking().Where(one => one.IsEnabled)
            .OrderBy(one => one.Id).Select(one => new Owner(one.Name, one.Address)).ToArrayAsync(ct);

    private static Task<Owner[]> InterfacesAsync(AppDbContext db, CancellationToken ct) =>
        db.Configs.AsNoTracking().Where(one => one.IsEnabled).OrderBy(one => one.Id)
            .Select(one => new Owner(one.Name, one.Address)).ToArrayAsync(ct);

    private static Task<Owner[]> ClientsAsync(AppDbContext db, CancellationToken ct) =>
        (from client in db.Clients.AsNoTracking()
         join config in db.Configs.AsNoTracking() on client.ConfigId equals config.Id
         where client.IsEnabled && config.IsEnabled
         orderby client.Id
         select new Owner(client.Name, client.Address)).ToArrayAsync(ct);

    private static AwgAllowedIp[] Added(IEnumerable<string> proposed, IEnumerable<string> previous) =>
        [.. Ranges(proposed).Except(Ranges(previous))];

    private static IEnumerable<AwgAllowedIp> Ranges(string addresses) => Ranges(Parts(addresses));

    private static IEnumerable<AwgAllowedIp> Ranges(IEnumerable<string> addresses) =>
        addresses.Select(one => AwgAllowedIp.TryParse(one, out var range) ? range : null).OfType<AwgAllowedIp>();

    private static string[] Parts(string address) =>
        address.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
