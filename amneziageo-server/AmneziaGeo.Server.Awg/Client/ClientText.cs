using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Panel;

namespace AmneziaGeo.Server.Awg.Client;

/// <summary>
/// Writes the configuration a client connects with.
/// </summary>
public static class ClientText
{
    /// <summary>
    /// Returns the configuration of a client as it is handed out.
    /// </summary>
    public static string Text(
        ServerConfig config,
        TunnelClient client,
        ClientTemplate? template = null,
        IReadOnlyList<string>? resolver = null,
        IReadOnlyList<string>? panel = null,
        DnsFiles? files = null,
        ServiceTlsIdentity? services = null,
        string? proxyList = null,
        string? updateSources = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(client);

        var line = Dns(config, client, template, resolver, panel, files);

        // A field the template leaves empty takes what the endpoint holds, and only then the built in value.
        var dns = line.Servers;
        var ranges = Routed(config, client, template, line);
        var mtu = template?.Mtu ?? config.Mtu;
        var keepalive = template?.Keepalive ?? config.Keepalive;

        var text = new StringBuilder();
        text.Append("[Interface]\n");
        Line(text, "PrivateKey", client.PrivateKey);
        Line(text, "Address", string.Join(", ", client.Address));
        Line(text, "DNS", string.Join(", ", dns));
        if (mtu > 0)
        {
            Line(text, "MTU", Number(mtu));
        }

        foreach (var field in ObfuscationFields(config.Obfuscation))
        {
            Line(text, field.Key, field.Value);
        }

        if (ConfigServices.Moved(config))
        {
            Line(text, "# AmneziaGeo Services", Number(config.ServicesPort));
        }

        if (services is not null)
        {
            Line(text, "# AmneziaGeo Services TLS Name", services.Name);
            if (services.Pin.Length > 0)
            {
                Line(text, "# AmneziaGeo Services TLS Pin", services.Pin);
            }
        }

        Line(text, "# AmneziaGeo Proxy List", proxyList);
        Line(text, "# AmneziaGeo Update Sources", updateSources);

        text.Append("\n[Peer]\n");
        Line(text, "PublicKey", config.PublicKey);
        Line(text, "PresharedKey", Preshared(config, client));
        Line(text, "AllowedIPs", string.Join(", ", ranges));
        Line(text, "Endpoint", Endpoint(config));
        if (keepalive > 0)
        {
            Line(text, "PersistentKeepalive", Number(keepalive));
        }

        return text.ToString();
    }

    /// <summary>
    /// Returns the name the configuration of a client is saved under.
    /// </summary>
    public static string FileName(ServerConfig config, TunnelClient client, string template = ConfigName.Default, string host = "")
    {
        return $"{ConfigName.File(Title(config, client, template, host))}.conf";
    }

    /// <summary>
    /// Returns the name the configuration of a client goes by.
    /// </summary>
    public static string Title(ServerConfig config, TunnelClient client, string template = ConfigName.Default, string host = "")
    {
        ArgumentNullException.ThrowIfNull(template);

        var name = ConfigName.Fill(template, Values(config, client, host));

        return name.Length > 0 ? name : Stamp(client);
    }

    /// <summary>
    /// Returns what the substitutions of the name template stand for with a client.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Values(ServerConfig config, TunnelClient client, string host = "")
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(host);

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOST"] = config.Host.Length > 0 ? config.Host : host,
            ["INTERFACE"] = config.Name,
            ["CLIENT"] = client.Name,
            ["ID"] = client.Id.ToString(CultureInfo.InvariantCulture),
            ["PORT"] = Number(config.ListenPort),
            ["NOTE"] = client.Note,
            ["DATE"] = client.CreatedUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// Returns when a client was added, down to the millisecond, as the name of a configuration nothing else names.
    /// </summary>
    public static string Stamp(TunnelClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        return client.CreatedUtc.UtcDateTime.ToString("yyyy-MM-dd-HH-mm-ss-fff", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Returns the key a client adds to the handshake.
    /// </summary>
    public static string Preshared(ServerConfig config, TunnelClient client)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(client);

        return client.PresharedKey.Length > 0 ? client.PresharedKey : config.PresharedKey;
    }

    /// <summary>
    /// Returns the address and port a client sends packets to.
    /// </summary>
    public static string Endpoint(ServerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.Host.Length == 0)
        {
            return string.Empty;
        }

        var host = IPAddress.TryParse(config.Host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{config.Host}]"
            : config.Host;

        return $"{host}:{Number(config.ListenPort)}";
    }

    /// <summary>
    /// Returns the name servers the file of a client names, as the client, its template or the server picks them.
    /// </summary>
    public static ClientDns Dns(
        ServerConfig config,
        TunnelClient client,
        ClientTemplate? template = null,
        IReadOnlyList<string>? resolver = null,
        IReadOnlyList<string>? panel = null,
        DnsFiles? files = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(client);

        var needed = resolver is { Count: > 0 } ? resolver : null;
        var offered = (panel ?? resolver) is { Count: > 0 } answered ? answered : null;
        if (template?.RoutesByName() == true && offered is not null)
        {
            return new ClientDns(offered, DnsFrom.StandIns, DnsChoice.Panel, true);
        }

        var (from, choice, servers) = Chosen(client, template, files);
        var otherwise = template is null || template.IsDefault ? config.Dns : Either(config.Dns, TemplateDefaults.Dns);

        return choice switch
        {
            DnsChoice.Panel when offered is not null => new ClientDns(offered, from, choice, true),
            DnsChoice.Own when servers.Count > 0 => new ClientDns(servers, from, choice, false),
            DnsChoice.Network => new ClientDns([], from, choice, false),
            DnsChoice.Routing or DnsChoice.Auto when needed is not null => new ClientDns(needed, from, choice, true),
            _ => new ClientDns(otherwise, from, choice, false),
        };
    }

    /// <summary>
    /// Returns where the name servers of a client are picked, what is picked there and the servers written with it.
    /// </summary>
    public static (DnsFrom From, DnsChoice Choice, IReadOnlyList<string> Servers) Chosen(
        TunnelClient client,
        ClientTemplate? template,
        DnsFiles? files = null)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (client.DnsMode != DnsChoice.Auto)
        {
            return (DnsFrom.Client, client.DnsMode, client.Dns);
        }

        if (template is { DnsMode: not DnsChoice.Auto })
        {
            return (DnsFrom.Template, template.DnsMode, template.Dns);
        }

        var server = files ?? DnsFiles.Usual;

        return (DnsFrom.Server, server.Mode, server.Servers);
    }

    /// <summary>
    /// Tells whether a client picks the resolver of the panel, itself or through its template or the server.
    /// </summary>
    public static bool Picks(TunnelClient client, ClientTemplate? template, DnsFiles? files = null) =>
        template?.RoutesByName() != true && Chosen(client, template, files).Choice == DnsChoice.Panel;

    /// <summary>
    /// Returns the ranges a client routes into the tunnel with the name servers its file names.
    /// </summary>
    public static IReadOnlyList<string> Routed(ServerConfig config, TunnelClient client, ClientTemplate? template, ClientDns line)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(line);

        return Reaching(Carried(config, client, template, line.From == DnsFrom.StandIns), line.Servers, config.Address);
    }

    private static IReadOnlyList<string> Either(IReadOnlyList<string> own, IReadOnlyList<string> otherwise) =>
        own.Count > 0 ? own : otherwise;

    // Returns the ranges the client routes into the tunnel before the name servers join them.
    private static IReadOnlyList<string> Carried(ServerConfig config, TunnelClient client, ClientTemplate? template, bool stood)
    {
        if (template is null)
        {
            return config.AllowedIps;
        }

        if (template.IsDefault && !stood && template.AllowedIps.Count == 0)
        {
            return config.AllowedIps;
        }

        return stood
            ? [.. template.AllowedIps, TemplateDefaults.StandIns]
            : Either(template.AllowedIps, Either(config.AllowedIps, TemplateDefaults.AllowedIps(client.Address)));
    }

    // Adds the name servers inside the network of the endpoint that the ranges leave out.
    private static IReadOnlyList<string> Reaching(IReadOnlyList<string> ranges, IReadOnlyList<string> dns, IReadOnlyList<string> network)
    {
        var own = Ranges(network);
        var inside = Ranges(dns).Where(server => own.Exists(range => ClientPool.Inside(range, server.Address))).ToList();
        if (inside.Count == 0)
        {
            return ranges;
        }

        var held = Ranges(ranges);
        var added = inside
            .Where(server => !held.Exists(range => ClientPool.Inside(range, server.Address)))
            .Select(server => server.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return added.Length == 0 ? ranges : [.. ranges, .. added];
    }

    private static List<AwgAllowedIp> Ranges(IEnumerable<string> texts) =>
        [.. texts.Select(text => AwgAllowedIp.TryParse(text, out var range) ? range : null).OfType<AwgAllowedIp>()];

    public static IReadOnlyDictionary<string, string> ObfuscationFields(ObfuscationSettings obfuscation)
    {
        ArgumentNullException.ThrowIfNull(obfuscation);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        Size("Jc", obfuscation.Jc);
        Size("Jmin", obfuscation.Jmin);
        Size("Jmax", obfuscation.Jmax);
        Size("S1", obfuscation.S1);
        Size("S2", obfuscation.S2);
        Size("S3", obfuscation.S3);
        Size("S4", obfuscation.S4);
        Add("H1", obfuscation.H1);
        Add("H2", obfuscation.H2);
        Add("H3", obfuscation.H3);
        Add("H4", obfuscation.H4);
        Add("I1", obfuscation.I1);
        Add("I2", obfuscation.I2);
        Add("I3", obfuscation.I3);
        Add("I4", obfuscation.I4);
        Add("I5", obfuscation.I5);
        Add("HeaderProtectionKey", obfuscation.HeaderProtectionKey);
        Add("ContentPaddingAddition", obfuscation.ContentPaddingAddition);
        Add("RekeyAfterTime", obfuscation.RekeyAfterTime);
        Add("RekeyTimeout", obfuscation.RekeyTimeout);
        Add("RejectAfterTime", obfuscation.RejectAfterTime);
        Add("KeepaliveTimeout", obfuscation.KeepaliveTimeout);
        Add("MaxHandshakeAttempts", obfuscation.MaxHandshakeAttempts);
        if (obfuscation.RandomTrailers)
        {
            Add("RandomTrailers", "on");
        }

        if (obfuscation.DisableCookies)
        {
            Add("DisableCookies", "on");
        }

        return fields;

        void Size(string name, int value)
        {
            if (value > 0)
            {
                Add(name, Number(value));
            }
        }

        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                fields.Add(name, value);
            }
        }
    }

    private static void Line(StringBuilder text, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            text.Append(key).Append(" = ").Append(value).Append('\n');
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
