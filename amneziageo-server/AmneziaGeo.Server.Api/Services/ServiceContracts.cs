using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;

namespace AmneziaGeo.Server.Api.Services;

/// <summary>
/// The token a client proves the keys of its configuration with.
/// </summary>
/// <param name="Key">The public key of the client, in base64.</param>
/// <param name="Time">When the token was counted, in seconds since 1970.</param>
/// <param name="Nonce">The random bytes of the token, in base64.</param>
/// <param name="Proof">The mark counted from the secret the client and the endpoint share, in base64.</param>
/// <param name="Says">What the application says about itself, sealed under that secret; null when it says nothing.</param>
public sealed record HelloRequest(string? Key, long Time, string? Nonce, string? Proof, SealedAnswer? Says = null);

/// <summary>
/// What the services refuse a token with.
/// </summary>
/// <param name="Error">The code of the refusal.</param>
/// <param name="Message">What went wrong, in words.</param>
/// <param name="Time">The clock of the server in seconds since 1970, named when the token ran out.</param>
public sealed record HelloFailure(string Error, string Message, long? Time = null);

/// <summary>
/// What the server lets a client that proved its key know about itself.
/// </summary>
/// <param name="Server">The name the server answers under.</param>
/// <param name="Version">The version of the server.</param>
/// <param name="Client">The name of the client behind the key.</param>
/// <param name="Features">The arguments of every feature offered to this client, by feature name.</param>
public sealed record FeatureResponse(
    string Server,
    string Version,
    string Client,
    IReadOnlyDictionary<string, object> Features);

/// <summary>
/// Arguments of the websocket feature.
/// </summary>
/// <param name="Port">The TCP port the websocket answers on.</param>
/// <param name="Path">The path the websocket comes under.</param>
public sealed record WebSocketFeature(int Port, string Path);

/// <summary>
/// Arguments of the inbound feature.
/// </summary>
/// <param name="Mode">What the client takes from the tunnel.</param>
public sealed record InboundFeature(string Mode);

/// <summary>
/// Arguments of the disconnect feature.
/// </summary>
/// <param name="Port">The TCP port the client takes the signal on, at its address inside the tunnel.</param>
/// <param name="From">The addresses the signal comes from.</param>
/// <param name="Allowed">Whether the choice to take the signal is left to the application.</param>
public sealed record DisconnectFeature(int Port, IReadOnlyList<string> From, bool Allowed);

/// <summary>
/// The addresses one leg of a measurement goes to.
/// </summary>
/// <param name="Down">The address the client pulls bytes from.</param>
/// <param name="Up">The address the client sends bytes to.</param>
public sealed record SpeedLeg(string Down, string Up);

/// <summary>
/// Arguments of the speed feature.
/// </summary>
/// <param name="Inside">The addresses inside the tunnel.</param>
/// <param name="Outside">The addresses outside the tunnel.</param>
/// <param name="Limit">The most bytes one leg carries.</param>
/// <param name="Expires">When the pass in the addresses stops answering.</param>
public sealed record SpeedFeature(SpeedLeg Inside, SpeedLeg Outside, long Limit, DateTimeOffset Expires);

/// <summary>
/// Arguments of the feature of the services inside the tunnel.
/// </summary>
/// <param name="Origin">Where the hello answers plain inside the tunnel.</param>
public sealed record InsideFeature(string Origin);

/// <summary>
/// Arguments of the feature that says where the services of the endpoint answer.
/// </summary>
/// <param name="Port">The TCP port the services answer on at the host of the endpoint.</param>
/// <param name="Inside">Where the services answer inside the tunnel, empty where the endpoint holds no address there.</param>
public sealed record ServicesFeature(int Port, string Inside);

/// <summary>
/// Arguments of the subscription feature.
/// </summary>
/// <param name="Url">The address the client reads its subscription at.</param>
/// <param name="Revision">The mark of what the subscription hands out now.</param>
/// <param name="Pin">The SHA-256 of the certificate the address answers under, empty when the address is elsewhere.</param>
/// <param name="Fault">What keeps the client from reading the subscription: a certificate not every client takes; empty
/// when nothing does.</param>
/// <param name="Detail">The date, the name or the authority the fault is about.</param>
public sealed record SubscriptionFeature(string Url, string Revision, string Pin, string Fault = "", string Detail = "", string ConfigurationRevision = "");

/// <summary>
/// One geo source the client fetches its lists from.
/// </summary>
/// <param name="Name">The name the source is known by.</param>
/// <param name="Kind">Whether the source holds address lists or site lists.</param>
/// <param name="Url">The address the file of the source is fetched from.</param>
/// <param name="Mirror">The server address of an AmneziaGeo database.</param>
/// <param name="Pin">The certificate SHA-256 on the server address.</param>
/// <param name="Digest">The file SHA-256 for an address inside the tunnel.</param>
public sealed record SourceItem(string Name, string Kind, string Url, string? Mirror = null, string? Pin = null, string? Digest = null);

/// <summary>
/// Arguments of the sources feature.
/// </summary>
/// <param name="Items">The geo sources the client holds, in the order the server reads them.</param>
public sealed record SourcesFeature(IReadOnlyList<SourceItem> Items);

/// <summary>
/// One routing list the client holds.
/// </summary>
/// <param name="Name">The name the list takes.</param>
/// <param name="Rules">The rules of the list, each led by what it does with the traffic.</param>
/// <param name="AllUdp">Whether every UDP packet goes through the tunnel.</param>
/// <param name="Full">Whether everything goes through the tunnel but what goes past it.</param>
/// <param name="Id">The identifier the client knows the list by.</param>
/// <param name="Updated">When the list was last changed.</param>
/// <param name="Default">Whether the client turns the list on when it adds it and routes by none.</param>
/// <param name="Source">The name the configuration of the client goes by.</param>
/// <param name="ReadOnly">Whether the client keeps the list from being changed and takes the versions of the server as they come.</param>
public sealed record PresetItem(
    string Name,
    IReadOnlyList<string> Rules,
    bool AllUdp,
    bool Full,
    string Id,
    DateTimeOffset Updated,
    bool Default,
    string Source,
    bool ReadOnly = false);

/// <summary>
/// Arguments of the presets feature.
/// </summary>
/// <param name="Lists">The routing lists the template of the client hands out, in its order.</param>
/// <param name="Only">Whether the client routes the configuration by these lists alone.</param>
public sealed record PresetsFeature(IReadOnlyList<PresetItem> Lists, bool Only = false);

/// <summary>
/// The name servers the file of the client names and the resolver of the panel inside the tunnel.
/// </summary>
/// <param name="Mode">What the client, its template or the server picked: `routing`, `panel`, `network`, `own` or `endpoint`.</param>
/// <param name="Servers">The name servers of the DNS line of the file, none when the file leaves them to the network.</param>
/// <param name="Resolver">The addresses the resolver of the panel answers the client on inside the tunnel, none while it does not.</param>
public sealed record DnsFeature(string Mode, IReadOnlyList<string> Servers, IReadOnlyList<string> Resolver);

/// <summary>
/// Where the client reads the releases of its own application.
/// </summary>
/// <param name="Url">The address the manifests of the channels and the files lie under.</param>
/// <param name="Default">Whether the client takes this server for its updates before it picks one itself.</param>
/// <param name="Pin">The SHA-256 of the certificate the address answers under, empty when it is not known.</param>
public sealed record UpdateSourceFeature(string Url, bool Default, string Pin);

/// <summary>
/// The ordered release sources and primary fields for clients using the previous format.
/// </summary>
public sealed record UpdatesFeature(string Url, bool Default, string Pin, IReadOnlyList<UpdateSourceFeature> Sources);

/// <summary>
/// One configuration a subscription publishes.
/// </summary>
/// <param name="Id">The identifier the file of the configuration is asked by at the address of the subscription.</param>
/// <param name="Name">The name the client shows the configuration under.</param>
/// <param name="Updated">When the configuration was last changed.</param>
/// <param name="Revision">The mark of the file, the digest of the text its address hands out.</param>
/// <param name="Default">Whether the client makes the configuration active when none is.</param>
/// <param name="Required">Whether the client takes a newer file of it without asking.</param>
/// <param name="Url">The address the file of the configuration is fetched from.</param>
public sealed record ConfigItem(
    string Id,
    string Name,
    DateTimeOffset Updated,
    string Revision,
    bool Default,
    bool Required,
    string Url);

/// <summary>
/// Arguments of the configs feature.
/// </summary>
/// <param name="Items">The configurations the subscription of the client publishes, in its order.</param>
public sealed record ConfigsFeature(IReadOnlyList<ConfigItem> Items);

/// <summary>
/// Arguments of the default feature, which the server offers for the configuration the client makes active when none
/// is.
/// </summary>
public sealed record DefaultFeature();

/// <summary>
/// Arguments of the update feature.
/// </summary>
/// <param name="Required">Whether the client takes a newer file of its configuration without asking.</param>
public sealed record UpdateFeature(bool Required);

/// <summary>
/// The client that proved its key and the request it asked with.
/// </summary>
/// <param name="Client">The client behind the key.</param>
/// <param name="Endpoint">The endpoint the client connects to.</param>
/// <param name="Template">The template of the client, or null for none.</param>
/// <param name="Context">The request of the client.</param>
public sealed record HelloPeer(TunnelClient Client, ServerConfig Endpoint, ClientTemplate? Template, HttpContext Context);

/// <summary>
/// One feature the server offers to a client that proved its key.
/// </summary>
public interface IHelloFeature
{
    /// <summary>
    /// The key of the feature in the dictionary.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Returns the arguments of the feature for a peer, or null when it is not offered.
    /// </summary>
    ValueTask<object?> OfferAsync(HelloPeer peer, CancellationToken ct);
}

/// <summary>
/// The names of what the server offers.
/// </summary>
public static class FeatureNames
{
    /// <summary>
    /// The word the server answers under, so a client knows what it reached.
    /// </summary>
    public const string Server = "amneziageo";

    /// <summary>
    /// The tunnel inside a websocket.
    /// </summary>
    public const string WebSocket = "websocket";

    /// <summary>
    /// The catalog of transport proxies.
    /// </summary>
    public const string Proxies = "proxies";

    /// <summary>
    /// What the client takes from the tunnel.
    /// </summary>
    public const string Inbound = "inbound";

    /// <summary>
    /// The signal that takes the tunnel of the client down.
    /// </summary>
    public const string Disconnect = "disconnect";

    public const string Routing = "routing";

    /// <summary>
    /// The measurement of the speed against the server.
    /// </summary>
    public const string Speed = "speed";

    /// <summary>
    /// The services inside the tunnel, plain.
    /// </summary>
    public const string Inside = "inside";

    /// <summary>
    /// Where the services of the endpoint answer.
    /// </summary>
    public const string Services = "services";

    /// <summary>
    /// The subscription of the client.
    /// </summary>
    public const string Subscription = "subscription";

    /// <summary>
    /// The geo sources the client holds.
    /// </summary>
    public const string Sources = "sources";

    /// <summary>
    /// The routing lists the client holds.
    /// </summary>
    public const string Presets = "presets";

    /// <summary>
    /// The name servers of the client and the resolver of the panel.
    /// </summary>
    public const string Dns = "dns";

    /// <summary>
    /// Where the client reads the releases of its own application.
    /// </summary>
    public const string Updates = "updates";

    /// <summary>
    /// The configurations the subscription of the client publishes.
    /// </summary>
    public const string Configs = "configs";

    /// <summary>
    /// The configuration the client makes active when none is.
    /// </summary>
    public const string Default = "default";

    /// <summary>
    /// Whether the client takes a newer file of its configuration without asking.
    /// </summary>
    public const string Update = "update";
}
