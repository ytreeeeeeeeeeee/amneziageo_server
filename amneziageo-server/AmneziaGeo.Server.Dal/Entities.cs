using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Core.Panel;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// A sign in that stays open until it is ended or reaches its ceiling.
/// </summary>
public sealed class SessionEntity
{
    public long Id { get; set; }

    public long UserId { get; set; }

    public AppUser? User { get; set; }

    public AuthScheme Scheme { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset AbsoluteEndUtc { get; set; }

    public DateTimeOffset? EndedUtc { get; set; }

    public string? Address { get; set; }

    public string? Agent { get; set; }
}

/// <summary>
/// A refresh token of a session, kept as a hash.
/// </summary>
public sealed class RefreshTokenEntity
{
    public long Id { get; set; }

    public long SessionId { get; set; }

    public SessionEntity? Session { get; set; }

    public byte[] TokenHash { get; set; } = [];

    public DateTimeOffset IssuedUtc { get; set; }

    public DateTimeOffset ExpiresUtc { get; set; }

    public DateTimeOffset? GraceEndUtc { get; set; }

    public DateTimeOffset? UsedUtc { get; set; }

    public long? ReplacedBy { get; set; }
}

/// <summary>
/// A long lived token that acts by a role, kept as a hash.
/// </summary>
public sealed class ApiTokenEntity
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public byte[] TokenHash { get; set; } = [];

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset? ExpiresUtc { get; set; }

    public DateTimeOffset? LastUsedUtc { get; set; }

    public string? LastAddress { get; set; }
}

/// <summary>
/// One line of the audit trail.
/// </summary>
public sealed class AuditEntity
{
    public long Id { get; set; }

    public DateTimeOffset AtUtc { get; set; }

    public long? UserId { get; set; }

    public AuthScheme Scheme { get; set; }

    public string Action { get; set; } = string.Empty;

    public string? Target { get; set; }

    public string? Detail { get; set; }

    public string? Address { get; set; }
}

/// <summary>
/// The obfuscation columns a table carries.
/// </summary>
public interface IObfuscated
{
    /// <summary>
    /// How many junk packets go before a handshake.
    /// </summary>
    int Jc { get; set; }

    /// <summary>
    /// The shortest junk packet, in bytes.
    /// </summary>
    int Jmin { get; set; }

    /// <summary>
    /// The longest junk packet, in bytes.
    /// </summary>
    int Jmax { get; set; }

    /// <summary>
    /// Junk prepended to a handshake initiation, in bytes.
    /// </summary>
    int S1 { get; set; }

    /// <summary>
    /// Junk prepended to a handshake response, in bytes.
    /// </summary>
    int S2 { get; set; }

    /// <summary>
    /// Junk prepended to a cookie reply, in bytes.
    /// </summary>
    int S3 { get; set; }

    /// <summary>
    /// Junk prepended to a transport packet, in bytes.
    /// </summary>
    int S4 { get; set; }

    /// <summary>
    /// The type written into a handshake initiation.
    /// </summary>
    string H1 { get; set; }

    /// <summary>
    /// The type written into a handshake response.
    /// </summary>
    string H2 { get; set; }

    /// <summary>
    /// The type written into a cookie reply.
    /// </summary>
    string H3 { get; set; }

    /// <summary>
    /// The type written into a transport packet.
    /// </summary>
    string H4 { get; set; }

    /// <summary>
    /// The first special junk packet.
    /// </summary>
    string? I1 { get; set; }

    /// <summary>
    /// The second special junk packet.
    /// </summary>
    string? I2 { get; set; }

    /// <summary>
    /// The third special junk packet.
    /// </summary>
    string? I3 { get; set; }

    /// <summary>
    /// The fourth special junk packet.
    /// </summary>
    string? I4 { get; set; }

    /// <summary>
    /// The fifth special junk packet.
    /// </summary>
    string? I5 { get; set; }

    /// <summary>
    /// The key the packet header is hidden with.
    /// </summary>
    string HeaderProtectionKey { get; set; }

    /// <summary>
    /// Padding added to the content of a transport packet.
    /// </summary>
    string ContentPaddingAddition { get; set; }

    /// <summary>
    /// When a session is renewed.
    /// </summary>
    string RekeyAfterTime { get; set; }

    /// <summary>
    /// How long a handshake attempt waits before it repeats.
    /// </summary>
    string RekeyTimeout { get; set; }

    /// <summary>
    /// When a session stops being accepted.
    /// </summary>
    string RejectAfterTime { get; set; }

    /// <summary>
    /// How long a quiet path is held open.
    /// </summary>
    string KeepaliveTimeout { get; set; }

    /// <summary>
    /// How many handshakes are attempted before the peer is given up on.
    /// </summary>
    string MaxHandshakeAttempts { get; set; }

    /// <summary>
    /// Whether random bytes are appended to packets.
    /// </summary>
    bool RandomTrailers { get; set; }

    /// <summary>
    /// Whether cookie replies are turned off.
    /// </summary>
    bool DisableCookies { get; set; }
}

/// <summary>
/// The settings of one server endpoint the panel holds.
/// </summary>
public sealed class ConfigEntity : IObfuscated
{
    public bool UdpPrivate { get; set; }

    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public int ListenPort { get; set; }

    public string Address { get; set; } = string.Empty;

    public string Ipv6AutoAddress { get; set; } = string.Empty;

    public string Dns { get; set; } = string.Empty;

    public string AllowedIps { get; set; } = string.Empty;

    public int Mtu { get; set; }

    public int Keepalive { get; set; }

    public int OfflineAfter { get; set; }

    public bool IsEnabled { get; set; } = true;

    public bool IsDefault { get; set; }

    public bool RequireUpdate { get; set; }

    public bool Nat { get; set; } = true;

    public bool Opened { get; set; }

    public string Blocked { get; set; } = string.Empty;

    public int Inbound { get; set; }

    public string? InboundAccessJson { get; set; }

    public bool WebSocket { get; set; }

    public int ServicesPort { get; set; }

    public string WebSocketPath { get; set; } = string.Empty;

    public string PrivateKey { get; set; } = string.Empty;

    public string PublicKey { get; set; } = string.Empty;

    public string PresharedKey { get; set; } = string.Empty;

    public int Jc { get; set; }

    public int Jmin { get; set; }

    public int Jmax { get; set; }

    public int S1 { get; set; }

    public int S2 { get; set; }

    public int S3 { get; set; }

    public int S4 { get; set; }

    public string H1 { get; set; } = string.Empty;

    public string H2 { get; set; } = string.Empty;

    public string H3 { get; set; } = string.Empty;

    public string H4 { get; set; } = string.Empty;

    public string? I1 { get; set; }

    public string? I2 { get; set; }

    public string? I3 { get; set; }

    public string? I4 { get; set; }

    public string? I5 { get; set; }

    /// <summary>
    /// Identifies the selected signature profile.
    /// </summary>
    public string? CpsProfile { get; set; }

    public string HeaderProtectionKey { get; set; } = string.Empty;

    public string ContentPaddingAddition { get; set; } = string.Empty;

    public string RekeyAfterTime { get; set; } = string.Empty;

    public string RekeyTimeout { get; set; } = string.Empty;

    public string RejectAfterTime { get; set; } = string.Empty;

    public string KeepaliveTimeout { get; set; } = string.Empty;

    public string MaxHandshakeAttempts { get; set; } = string.Empty;

    public bool RandomTrailers { get; set; }

    public bool DisableCookies { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// One geo database the panel downloads and matches rules against.
/// </summary>
public sealed class GeoSourceEntity
{
    public long Id { get; set; }

    public string DefaultKey { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public int Position { get; set; }

    public bool IsEnabled { get; set; }

    public DateTimeOffset? UpdatedUtc { get; set; }

    public string Sha256 { get; set; } = string.Empty;

    public int EntryCount { get; set; }

    public long Size { get; set; }

    public string ETag { get; set; } = string.Empty;

    public string LastModified { get; set; } = string.Empty;

    public string LastError { get; set; } = string.Empty;

    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>
/// Only the identity, routing and probe settings shared by every way out.
/// </summary>
public abstract class OutboundEntity
{
    public long Id { get; set; }

    public long? ParentId { get; set; }

    public long? ProxyId { get; set; }

    public string ProxyToken { get; set; } = string.Empty;

    public string DiscoveryJson { get; set; } = string.Empty;

    public string? CpsProfile { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public int Position { get; set; }

    public bool IsEnabled { get; set; }

    public string Dns { get; set; } = string.Empty;

    public string Probe { get; set; } = string.Empty;

    public int ProbeEvery { get; set; }

    public bool ClosePrivate { get; set; }

    public long Mark { get; set; }

    public int Table { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }

    /// <summary>
    /// Returns the settings specific to the kind of outbound the row holds.
    /// </summary>
    protected abstract OutboundConfig Settings();

    /// <summary>
    /// Reads the outbound the row holds, including its common settings.
    /// </summary>
    public OutboundConfig ToConfig() => Settings() with
    {
        Id = Id,
        ParentId = ParentId,
        ProxyId = ProxyId,
        ProxyToken = ProxyToken,
        Discovery = OutboundStore.ReadDiscovery(DiscoveryJson),
        Name = Name,
        Kind = Kind,
        Position = Position,
        IsEnabled = IsEnabled,
        Dns = Parts(Dns),
        Probe = Probe,
        ProbeEvery = ProbeEvery,
        ClosePrivate = ClosePrivate,
        Mark = (uint)Mark,
        Table = Table,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
    };

    /// <summary>
    /// Puts the common settings of an outbound into the row.
    /// </summary>
    public virtual void Update(OutboundConfig outbound)
    {
        Name = outbound.Name;
        ParentId = outbound.ParentId;
        ProxyId = outbound.ProxyId;
        ProxyToken = outbound.ProxyToken;
        DiscoveryJson = OutboundStore.DiscoveryText(outbound.Discovery);
        Kind = outbound.Kind;
        Position = outbound.Position;
        IsEnabled = outbound.IsEnabled;
        Dns = string.Join(", ", outbound.Dns);
        Probe = outbound.Probe.Trim();
        ProbeEvery = outbound.ProbeEvery;
        ClosePrivate = outbound.ClosePrivate;
        Mark = outbound.Mark;
        Table = outbound.Table;
    }

    /// <summary>
    /// Reads the addresses held together in a row.
    /// </summary>
    protected static string[] Parts(string text) =>
        text.Split([',', ' ', '\t', '\n', '\r'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// One way out through the host itself, as the database holds it.
/// </summary>
public sealed class LocalOutboundEntity : OutboundEntity
{
    /// <inheritdoc/>
    protected override OutboundConfig Settings() => new LocalOutboundConfig
    {
        Name = Name,
    };

    /// <inheritdoc/>
    public override void Update(OutboundConfig outbound)
    {
        if (outbound is not LocalOutboundConfig)
        {
            throw new InvalidOperationException("the local row requires local settings");
        }

        base.Update(outbound);
    }
}

/// <summary>
/// Settings for an existing interface, stored separately from AWG settings.
/// </summary>
public sealed class InterfaceOutboundEntity : OutboundEntity
{
    public string InterfaceName { get; set; } = string.Empty;
    public bool Ipv4 { get; set; }
    public bool Ipv6 { get; set; }
    public string Gateway4 { get; set; } = string.Empty;
    public string Gateway6 { get; set; } = string.Empty;

    protected override OutboundConfig Settings() => new InterfaceOutboundConfig
    {
        Name = Name, Device = InterfaceName, Ipv4 = Ipv4, Ipv6 = Ipv6,
        Gateway4 = Gateway4, Gateway6 = Gateway6,
    };

    public override void Update(OutboundConfig outbound)
    {
        if (outbound is not InterfaceOutboundConfig settings)
        {
            throw new InvalidOperationException("the interface row requires interface settings");
        }

        base.Update(outbound);
        InterfaceName = settings.Device;
        Ipv4 = settings.Ipv4;
        Ipv6 = settings.Ipv6;
        Gateway4 = settings.Gateway4;
        Gateway6 = settings.Gateway6;
    }
}

/// <summary>
/// AmneziaWG-only settings, stored separately from the common outbound row.
/// </summary>
public sealed class AwgOutboundEntity : OutboundEntity, IObfuscated
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }

    public string Proxy { get; set; } = string.Empty;

    public string PrivateKey { get; set; } = string.Empty;

    public string PublicKey { get; set; } = string.Empty;

    public string PeerKey { get; set; } = string.Empty;

    public string PresharedKey { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public int Mtu { get; set; }

    public int Keepalive { get; set; }

    public int Jc { get; set; }

    public int Jmin { get; set; }

    public int Jmax { get; set; }

    public int S1 { get; set; }

    public int S2 { get; set; }

    public int S3 { get; set; }

    public int S4 { get; set; }

    public string H1 { get; set; } = string.Empty;

    public string H2 { get; set; } = string.Empty;

    public string H3 { get; set; } = string.Empty;

    public string H4 { get; set; } = string.Empty;

    public string? I1 { get; set; }

    public string? I2 { get; set; }

    public string? I3 { get; set; }

    public string? I4 { get; set; }

    public string? I5 { get; set; }

    /// <summary>
    /// Identifies the selected signature profile.
    /// </summary>
    public string HeaderProtectionKey { get; set; } = string.Empty;

    public string ContentPaddingAddition { get; set; } = string.Empty;

    public string RekeyAfterTime { get; set; } = string.Empty;

    public string RekeyTimeout { get; set; } = string.Empty;

    public string RejectAfterTime { get; set; } = string.Empty;

    public string KeepaliveTimeout { get; set; } = string.Empty;

    public string MaxHandshakeAttempts { get; set; } = string.Empty;

    public bool RandomTrailers { get; set; }

    public bool DisableCookies { get; set; }

    /// <inheritdoc/>
    protected override OutboundConfig Settings() => new AwgOutboundConfig
    {
        Name = Name,
        Host = Host,
        Port = Port,
        Proxy = Proxy,
        PrivateKey = PrivateKey,
        PublicKey = PublicKey,
        PeerKey = PeerKey,
        PresharedKey = PresharedKey,
        Address = Parts(Address),
        Mtu = Mtu,
        Keepalive = Keepalive,
        Obfuscation = Obfuscations.Of(this),
        CpsProfile = CpsProfile,
    };

    /// <inheritdoc/>
    public override void Update(OutboundConfig outbound)
    {
        if (outbound is not AwgOutboundConfig awg)
        {
            throw new InvalidOperationException("the AmneziaWG row requires AmneziaWG settings");
        }

        base.Update(outbound);
        Host = awg.Host.Trim();
        Port = awg.Port;
        Proxy = awg.Proxy.Trim();
        PrivateKey = awg.PrivateKey;
        PublicKey = PrivateKey.Length > 0 ? Curve25519.PublicOf(PrivateKey) : string.Empty;
        PeerKey = awg.PeerKey.Trim();
        PresharedKey = awg.PresharedKey.Trim();
        Address = string.Join(", ", awg.Address);
        Mtu = awg.Mtu;
        Keepalive = awg.Keepalive;
        Obfuscations.Write(this, awg.Obfuscation);
        CpsProfile = awg.CpsProfile;
    }
}

/// <summary>
/// One routing rule as the database holds it.
/// </summary>
public sealed class RoutingEntryEntity
{
    public string? ProxyChoice { get; set; }

    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Position { get; set; }
    public bool IsEnabled { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Outbound { get; set; } = string.Empty;
    public string Clients { get; set; } = string.Empty;
    public string Inbounds { get; set; } = string.Empty;
    public string Ports { get; set; } = string.Empty;
    public string SourcePorts { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public ICollection<RoutingEntryRuleEntity> Matches { get; set; } = new List<RoutingEntryRuleEntity>();
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// Stores an ordered rule reference.
/// </summary>
public sealed class RoutingEntryRuleEntity
{
    public long EntryId { get; set; }
    public long RuleId { get; set; }
    public int Position { get; set; }
    public TrafficRuleEntity Rule { get; set; } = null!;
}

/// <summary>
/// Stores destinations and name servers.
/// </summary>
public sealed class TrafficRuleEntity
{
    public long Id { get; set; }
    public string? DefaultKey { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Targets { get; set; } = string.Empty;
    public string DnsMode { get; set; } = TrafficDnsMode.Custom;
    public string Dns { get; set; } = string.Empty;
    public string DnsMembers { get; set; } = "{}";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// The settings of the panel as the database holds them.
/// </summary>
public sealed class PanelEntity
{
    public long Id { get; set; }

    public string Listen { get; set; } = string.Empty;

    public string Domains { get; set; } = string.Empty;

    public int Port { get; set; }

    public bool Opened { get; set; }

    public string Path { get; set; } = string.Empty;

    public string Certificate { get; set; } = string.Empty;

    public string CertificateKey { get; set; } = string.Empty;

    public string Language { get; set; } = string.Empty;

    public bool Prereleases { get; set; }

    public string NameTemplate { get; set; } = string.Empty;

    public string ProxyNameTemplate { get; set; } = ProxyName.Default;

    public bool LocalComponents { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// The resolver the panel runs for the clients of the tunnels.
/// </summary>
public sealed class DnsSettingsEntity
{
    public long Id { get; set; }

    public bool IsEnabled { get; set; }

    public int Port { get; set; }

    public string Listen { get; set; } = string.Empty;

    public int NameMinutes { get; set; }

    public int CacheSize { get; set; }

    public int MinTtl { get; set; }

    public int MaxTtl { get; set; }

    public int FilesMode { get; set; } = 5;

    public string FilesDns { get; set; } = string.Empty;

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// One address a rule stands on as the database holds it.
/// </summary>
public sealed class DnsStandingEntity
{
    public long Id { get; set; }

    public long RuleId { get; set; }

    public string Address { get; set; } = string.Empty;

    public DateTimeOffset? ExpiresUtc { get; set; }

    public DateTimeOffset SeenUtc { get; set; }
}

/// <summary>
/// One name the resolver answers with a stand-in address as the database holds it.
/// </summary>
public sealed class StandInEntity
{
    public string Scope { get; set; } = string.Empty;

    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public string Real { get; set; } = string.Empty;

    public DateTimeOffset? ExpiresUtc { get; set; }

    public DateTimeOffset SeenUtc { get; set; }
}

/// <summary>
/// One acceptance of the terms of use of the panel as the database holds it.
/// </summary>
public sealed class TermsEntity
{
    public long Id { get; set; }

    public int Version { get; set; }

    public long? UserId { get; set; }

    public string Login { get; set; } = string.Empty;

    public DateTimeOffset AcceptedUtc { get; set; }
}

/// <summary>
/// One balancer as the database holds it.
/// </summary>
public sealed class BalancerEntity
{
    public string ProxyChoices { get; set; } = "{}";

    public long Id { get; set; }

    public string Dns { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int Position { get; set; }

    public bool IsEnabled { get; set; }

    public string Strategy { get; set; } = string.Empty;

    public string Members { get; set; } = string.Empty;

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// One client of an endpoint as the database holds it.
/// </summary>
public sealed class ClientEntity
{
    public long Id { get; set; }

    public long ConfigId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string PrivateKey { get; set; } = string.Empty;

    public string PublicKey { get; set; } = string.Empty;

    public string PresharedKey { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public bool IsEnabled { get; set; }

    public string Note { get; set; } = string.Empty;

    public long? TemplateId { get; set; }

    public string? ProxyIds { get; set; }

    public string SubscriptionId { get; set; } = string.Empty;

    public long DailyLimit { get; set; }

    public ulong TrafficResetRx { get; set; }

    public ulong TrafficResetTx { get; set; }

    public DateTimeOffset? TrafficResetUtc { get; set; }

    public string? LimitsJson { get; set; }

    public bool OverrideLimits { get; set; }

    public int Inbound { get; set; }

    public string? InboundAccessJson { get; set; }

    public bool Disconnect { get; set; } = true;

    public bool DisconnectRefused { get; set; }

    public bool ResolverHanded { get; set; }

    public int DnsMode { get; set; }

    public string Dns { get; set; } = string.Empty;

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// The traffic of one client over one day as the database holds it.
/// </summary>
public sealed class TrafficEntity
{
    public long Id { get; set; }

    public long ClientId { get; set; }

    public DateOnly Day { get; set; }

    public long Rx { get; set; }

    public long Tx { get; set; }

    public long SeenRx { get; set; }

    public long SeenTx { get; set; }
}

/// <summary>
/// Keeps the traffic of a client over a calendar period.
/// </summary>
public sealed class TrafficPeriodEntity
{
    public long ClientId { get; set; }

    public string Period { get; set; } = TrafficLimitPeriod.Month;

    public DateTimeOffset StartedUtc { get; set; }

    public DateTimeOffset EndsUtc { get; set; }

    public long Rx { get; set; }

    public long Tx { get; set; }

    public long SeenRx { get; set; }

    public long SeenTx { get; set; }

    public string Generation { get; set; } = string.Empty;

    public DateTimeOffset ObservedUtc { get; set; }
}

/// <summary>
/// The settings of the subscriptions as the database holds them.
/// </summary>
public sealed class SubscriptionEntity
{
    public long Id { get; set; }

    public bool IsEnabled { get; set; }

    public bool Separate { get; set; }

    public string Listen { get; set; } = string.Empty;

    public string Domains { get; set; } = string.Empty;

    public int Port { get; set; }

    public bool Opened { get; set; }

    public string Path { get; set; } = string.Empty;

    public string Certificate { get; set; } = string.Empty;

    public string CertificateKey { get; set; } = string.Empty;

    public int UpdateHours { get; set; }

    public int LinkedRefreshMinutes { get; set; } = 15;

    public string Title { get; set; } = string.Empty;

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// One client template as the database holds it.
/// </summary>
public sealed class TemplateEntity
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Entries { get; set; } = string.Empty;

    public string? DnsSnapshotJson { get; set; }

    public string RoutingDnsJson { get; set; } = string.Empty;

    public string AllowedIps { get; set; } = string.Empty;

    public string Missed { get; set; } = string.Empty;

    public string Dns { get; set; } = string.Empty;

    public int? Mtu { get; set; }

    public int? Keepalive { get; set; }

    public bool StandIns { get; set; }

    public int DnsMode { get; set; }

    public string Presets { get; set; } = string.Empty;

    public string ProxyIds { get; set; } = string.Empty;
    public bool ProxyFailover { get; set; }

    public bool PresetsOnly { get; set; }

    public string? LimitsJson { get; set; }

    public DateTimeOffset? RefreshedUtc { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// One routing preset as the database holds it.
/// </summary>
public sealed class RoutingPresetEntity
{
    public string? DefaultKey { get; set; }

    public long Id { get; set; }

    public string Uid { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Proxy { get; set; } = string.Empty;

    public string Direct { get; set; } = string.Empty;

    public string Block { get; set; } = string.Empty;

    public bool AllUdp { get; set; }

    public bool Full { get; set; }

    public bool IsDefault { get; set; }

    public bool ReadOnly { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// The settings of the connection log as the database holds them.
/// </summary>
public sealed class AccessEntity
{
    public long Id { get; set; }

    public bool IsEnabled { get; set; }

    public int Days { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// The set of standard entries a store has been given, as the database holds it.
/// </summary>
public sealed class SeedEntity
{
    public string Name { get; set; } = string.Empty;

    public int Version { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>
/// The settings of the releases of the client as the database holds them.
/// </summary>
public sealed class ClientUpdateEntity
{
    public long Id { get; set; }

    public bool IsEnabled { get; set; }

    public string Source { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public string Directory { get; set; } = string.Empty;

    public int Port { get; set; }

    public string Path { get; set; } = string.Empty;

    public bool IsDefault { get; set; }

    public string AdditionalSourcesJson { get; set; } = "[]";

    public bool LinkedOnly { get; set; }

    public string? ReleaseSyncJson { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}
