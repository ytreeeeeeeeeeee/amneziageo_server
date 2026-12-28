using AmneziaGeo.Server.Awg.Client;

namespace AmneziaGeo.Server.Subscriptions;

/// <summary>
/// What the page of a subscription shows: its title, its name, how often a client reads it again, the traffic its
/// clients made today against their daily limits added up, and its configurations.
/// </summary>
public sealed record SubscriptionView(
    string Title,
    string Name,
    int Hours,
    ulong Upload,
    ulong Download,
    ulong Total,
    IReadOnlyList<ClientSheet> Configs);
