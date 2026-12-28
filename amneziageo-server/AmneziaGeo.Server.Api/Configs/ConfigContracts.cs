using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;

namespace AmneziaGeo.Server.Api.Configs;

/// <summary>
/// The obfuscation of an endpoint as the interface reads and sends it.
/// </summary>
public sealed record ObfuscationBody(
    int Jc,
    int Jmin,
    int Jmax,
    int S1,
    int S2,
    int S3,
    int S4,
    string? H1,
    string? H2,
    string? H3,
    string? H4,
    string? I1,
    string? I2,
    string? I3,
    string? I4,
    string? I5,
    string? HeaderProtectionKey,
    string? ContentPaddingAddition,
    string? RekeyAfterTime,
    string? RekeyTimeout,
    string? RejectAfterTime,
    string? KeepaliveTimeout,
    string? MaxHandshakeAttempts,
    bool RandomTrailers,
    bool DisableCookies,
    string? CpsProfile = null);

/// <summary>
/// An endpoint as the interface reads it.
/// </summary>
public sealed record ConfigResponse(
    long Id,
    string Name,
    string Host,
    int ListenPort,
    string[] Address,
    string[] Dns,
    string[] AllowedIps,
    int Mtu,
    int Keepalive,
    int OfflineAfter,
    bool IsEnabled,
    bool Nat,
    bool Opened,
    string Inbound,
    bool WebSocket,
    int ServicesPort,
    string WebSocketPath,
    string[] Blocked,
    string PublicKey,
    string? PrivateKey,
    string? PresharedKey,
    ObfuscationBody Obfuscation,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    bool IsDefault = false,
    bool RequireUpdate = false,
    bool UdpPrivate = false,
    bool HasPresharedKey = false,
    string Ipv6AutoAddress = "",
    InboundAccessPolicy? InboundAccess = null,
    ConfigSubnetOverlap? SubnetOverlap = null);

/// <summary>
/// An endpoint as the interface sends it; keep leaves a port the panel held open and holds no longer open in the
/// firewall of the host, as a rule of the host, instead of closing it.
/// </summary>
public sealed record ConfigRequest(
    string? Name,
    string? Host,
    int ListenPort,
    string[]? Address,
    string[]? Dns,
    string[]? AllowedIps,
    int Mtu,
    int Keepalive,
    bool? IsEnabled,
    bool? Nat,
    bool? Opened,
    string[]? Blocked,
    string? PrivateKey,
    string? PresharedKey,
    ObfuscationBody? Obfuscation,
    int? OfflineAfter = null,
    string? Inbound = null,
    bool? WebSocket = null,
    int? ServicesPort = null,
    string? WebSocketPath = null,
    bool? Keep = null,
    bool? IsDefault = null,
    bool? RequireUpdate = null,
    IReadOnlyList<long>? Rules = null,
    bool? UdpPrivate = null,
    bool Defer = false,
    string? ExpectedRevision = null,
    string? ExpectedDraftRevision = null,
    string? ExpectedClientsRevision = null,
    string? Ipv6AutoAddress = null,
    InboundAccessPolicy? InboundAccess = null);

/// <summary>
/// What a request to turn an endpoint on or off carries.
/// </summary>
/// <param name="On">Whether the endpoint runs.</param>
public sealed record ConfigSwitchRequest(bool? On);

/// <summary>
/// What putting an endpoint on the host produced, as the interface reads it.
/// </summary>
public sealed record ConfigSyncResponse(string Name, bool IsDone, string Message);

/// <summary>
/// The refusal of the host to raise an endpoint or its websocket, which the panel kept and turned off.
/// </summary>
public sealed record ConfigRaiseFailure(string Error, string Message, long Id);

/// <summary>
/// The interface file an endpoint is read from.
/// </summary>
public sealed record ConfigImportRequest(string? Name, string? Text);

/// <summary>
/// A key pair as the interface reads it.
/// </summary>
public sealed record KeyPairResponse(string PrivateKey, string PublicKey);

/// <summary>
/// A single key as the interface reads it.
/// </summary>
public sealed record KeyResponse(string Key);

/// <summary>
/// Turns endpoints between the shape the panel holds and the shape the interface reads.
/// </summary>
public static class ConfigAnswers
{
    /// <summary>
    /// Describes an endpoint as the interface reads it, with the private and header protection keys only for a caller that changes it.
    /// </summary>
    public static ConfigResponse Config(ServerConfig config, bool secrets) => new(
        config.Id,
        config.Name,
        config.Host,
        config.ListenPort,
        [.. config.Address],
        [.. config.Dns],
        [.. config.AllowedIps],
        config.Mtu,
        config.Keepalive,
        config.OfflineAfter,
        config.IsEnabled,
        config.Nat,
        config.Opened,
        InboundName.Of(config.Inbound),
        config.WebSocket,
        config.ServicesPort,
        Awg.Config.ConfigServices.WebSocketPath(config),
        [.. config.Blocked],
        config.PublicKey,
        secrets ? config.PrivateKey : null,
        secrets ? config.PresharedKey : null,
        Obfuscation(config.Obfuscation, secrets, config.CpsProfile),
        config.CreatedUtc,
        config.UpdatedUtc,
        config.IsDefault,
        config.RequireUpdate,
        config.UdpPrivate,
        config.PresharedKey.Length > 0,
        config.Ipv6AutoAddress,
        config.InboundAccess);

    /// <summary>
    /// Describes the obfuscation of an endpoint as the interface reads it.
    /// </summary>
    public static ObfuscationBody Obfuscation(ObfuscationSettings settings, bool secrets, string? cpsProfile = null) => new(
        settings.Jc,
        settings.Jmin,
        settings.Jmax,
        settings.S1,
        settings.S2,
        settings.S3,
        settings.S4,
        settings.H1,
        settings.H2,
        settings.H3,
        settings.H4,
        settings.I1,
        settings.I2,
        settings.I3,
        settings.I4,
        settings.I5,
        secrets ? settings.HeaderProtectionKey : string.Empty,
        settings.ContentPaddingAddition,
        settings.RekeyAfterTime,
        settings.RekeyTimeout,
        settings.RejectAfterTime,
        settings.KeepaliveTimeout,
        settings.MaxHandshakeAttempts,
        settings.RandomTrailers,
        settings.DisableCookies,
        cpsProfile);

    /// <summary>
    /// Reads the endpoint an interface sends; a request without opened keeps the one held.
    /// </summary>
    public static ServerConfig Draft(ConfigRequest request, ServerConfig? held = null) => new()
    {
        Id = held?.Id ?? 0,
        CreatedUtc = held?.CreatedUtc ?? default,
        UpdatedUtc = held?.UpdatedUtc ?? default,
        Name = (request.Name ?? string.Empty).Trim(),
        Host = (request.Host ?? string.Empty).Trim(),
        ListenPort = request.ListenPort,
        UdpPrivate = request.UdpPrivate ?? held?.UdpPrivate ?? false,
        Address = request.Address ?? [],
        Ipv6AutoAddress = ConfigIpv6.Automatic(request.Address ?? [], request.Ipv6AutoAddress ?? held?.Ipv6AutoAddress ?? string.Empty),
        Dns = request.Dns ?? [],
        AllowedIps = request.AllowedIps ?? [],
        Mtu = request.Mtu,
        Keepalive = request.Keepalive,
        OfflineAfter = request.OfflineAfter ?? ConfigDefaults.OfflineAfter,
        IsEnabled = request.IsEnabled ?? true,
        IsDefault = request.IsDefault ?? held?.IsDefault ?? false,
        RequireUpdate = request.RequireUpdate ?? held?.RequireUpdate ?? false,
        Nat = request.Nat ?? true,
        Opened = request.Opened ?? held?.Opened ?? false,
        Inbound = InboundName.Read(request.Inbound, held?.Inbound ?? ClientInbound.Off),
        InboundAccess = request.InboundAccess ?? held?.InboundAccess,
        WebSocket = request.WebSocket ?? held?.WebSocket ?? false,
            ServicesPort = request.ServicesPort ?? held?.ServicesPort ?? 0,
        WebSocketPath = (request.WebSocketPath ?? held?.WebSocketPath ?? string.Empty).Trim().Trim('/'),
        Blocked = request.Blocked ?? [],
        PrivateKey = (request.PrivateKey ?? string.Empty).Trim(),
        PublicKey = Curve25519.IsKey(request.PrivateKey?.Trim())
            ? Curve25519.PublicOf(request.PrivateKey!.Trim()) : held?.PublicKey ?? string.Empty,
        PresharedKey = (request.PresharedKey ?? string.Empty).Trim(),
        Obfuscation = Settings(request.Obfuscation),
        CpsProfile = Profile(request.Obfuscation),
    };

    /// <summary>
    /// Reads the obfuscation an interface sends.
    /// </summary>
    public static ObfuscationSettings Settings(ObfuscationBody? body) => body is null
        ? new ObfuscationSettings()
        : new ObfuscationSettings
        {
            Jc = body.Jc,
            Jmin = body.Jmin,
            Jmax = body.Jmax,
            S1 = body.S1,
            S2 = body.S2,
            S3 = body.S3,
            S4 = body.S4,
            H1 = Text(body.H1),
            H2 = Text(body.H2),
            H3 = Text(body.H3),
            H4 = Text(body.H4),
            I1 = body.I1,
            I2 = body.I2,
            I3 = body.I3,
            I4 = body.I4,
            I5 = body.I5,
            HeaderProtectionKey = Text(body.HeaderProtectionKey),
            ContentPaddingAddition = Text(body.ContentPaddingAddition),
            RekeyAfterTime = Text(body.RekeyAfterTime),
            RekeyTimeout = Text(body.RekeyTimeout),
            RejectAfterTime = Text(body.RejectAfterTime),
            KeepaliveTimeout = Text(body.KeepaliveTimeout),
            MaxHandshakeAttempts = Text(body.MaxHandshakeAttempts),
            RandomTrailers = body.RandomTrailers,
            DisableCookies = body.DisableCookies,
        };

    internal static string? Profile(ObfuscationBody? body) => body?.CpsProfile switch
    {
        string name when CpsProfiles.Matches(name, body.I1)
            && string.IsNullOrWhiteSpace(body.I2) && string.IsNullOrWhiteSpace(body.I3)
            && string.IsNullOrWhiteSpace(body.I4) && string.IsNullOrWhiteSpace(body.I5) => name,
        "custom" when !string.IsNullOrWhiteSpace(body.I1) || !string.IsNullOrWhiteSpace(body.I2)
            || !string.IsNullOrWhiteSpace(body.I3) || !string.IsNullOrWhiteSpace(body.I4)
            || !string.IsNullOrWhiteSpace(body.I5) => "custom",
        _ => null,
    };

    private static string Text(string? value) => (value ?? string.Empty).Trim();
}
