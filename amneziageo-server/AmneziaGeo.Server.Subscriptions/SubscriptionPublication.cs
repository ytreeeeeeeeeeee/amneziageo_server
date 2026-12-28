using AmneziaGeo.Server.Awg.Client;

namespace AmneziaGeo.Server.Subscriptions;

/// <summary>
/// A version of a published subscription.
/// </summary>
public sealed record SubscriptionPublication
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    public string Id { get; init; } = string.Empty;

    public long Version { get; init; }

    public bool IsEnabled { get; init; } = true;

    public IReadOnlyList<ClientSheet> Configs { get; init; } = [];

    public IReadOnlyList<string> PublicKeys { get; init; } = [];

    public ulong Upload { get; init; }

    public ulong Download { get; init; }

    public ulong Total { get; init; }
}
