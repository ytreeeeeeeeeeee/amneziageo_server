using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Awg.Client;

namespace AmneziaGeo.Server.Subscriptions;

/// <summary>
/// Provides the current feed and device access for a subscription.
/// </summary>
public interface ISubscriptionSource
{
    /// <summary>
    /// Reads the current feed.
    /// </summary>
    Task<ClientFeed?> ReadAsync(string id, string host, CancellationToken ct);

    /// <summary>
    /// Reads the revision without recording a configuration download.
    /// </summary>
    async Task<string?> RevisionAsync(
        string id,
        string host,
        SubscriptionSettings settings,
        CancellationToken ct)
    {
        var feed = await ReadAsync(id, host, ct).ConfigureAwait(false);
        return feed is null ? null : SubscriptionAnswer.Revision(feed.Body);
    }

    /// <summary>
    /// Checks membership by public key.
    /// </summary>
    Task<bool> HasKeyAsync(string id, string publicKey, CancellationToken ct);
}
