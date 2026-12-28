using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Subscriptions;

namespace AmneziaGeo.Server.Api.Clients;

/// <summary>
/// Works the ranges of the client templates out anew and keeps what came out.
/// </summary>
public sealed class TemplateRenewer
{
    private readonly TemplateStore _store;

    private readonly TemplateRefresher _refresher;

    private readonly TimeProvider _time;

    private readonly ILogger<TemplateRenewer> _logger;

    private readonly ClientRoutingUpdates? _updates;
    private readonly SubscriptionChanges? _changes;

    /// <summary>
    /// ctor
    /// </summary>
    public TemplateRenewer(
        TemplateStore store,
        TemplateRefresher refresher,
        TimeProvider time,
        ILogger<TemplateRenewer> logger,
        ClientRoutingUpdates? updates = null,
        SubscriptionChanges? changes = null)
    {
        _store = store;
        _refresher = refresher;
        _time = time;
        _logger = logger;
        _updates = updates;
        _changes = changes;
    }

    /// <summary>
    /// Works out anew the templates with entries whose ranges are older than the age, all of them without one, and
    /// returns the names of the templates it renewed.
    /// </summary>
    public async Task<IReadOnlyList<string>> RenewAsync(TimeSpan? olderThan, CancellationToken ct)
    {
        var held = await _store.EffectiveListAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var renewed = new List<string>();

        foreach (var template in held.Where(one => Due(one, olderThan, now)))
        {
            if (await RenewAsync(template, ct).ConfigureAwait(false))
            {
                renewed.Add(template.Name);
            }
        }

        if (renewed.Count > 0)
        {
            _updates?.Refresh();
            _changes?.Published();
        }

        return renewed;
    }

    // Works one template out anew and tells whether its ranges were written.
    private async Task<bool> RenewAsync(ClientTemplate template, CancellationToken ct)
    {
        var pass = await _refresher.RenewAsync(template, ct).ConfigureAwait(false);
        if (pass.Silence is { } silence)
        {
            _logger.LogWarning(
                "template {Name}: all {Queries} DNS queries failed, keeping ranges from {Refreshed}: {Silence}",
                template.Name,
                pass.DnsQueries,
                template.RefreshedUtc,
                silence);

            return false;
        }

        if (!await _store.RenewAsync(pass.Template, ct).ConfigureAwait(false))
        {
            _logger.LogInformation("template {Name} was changed while its ranges were worked out", template.Name);

            return false;
        }

        if (pass.DnsFailures > 0)
        {
            _logger.LogWarning(
                "template {Name}: partial refresh, {Failed} of {Queries} DNS queries failed, kept previous answers where available, {Count} ranges",
                template.Name, pass.DnsFailures, pass.DnsQueries, pass.Template.AllowedIps.Count);
        }
        else
        {
            _logger.LogTrace(
                "template {Name} was worked out anew, {Count} ranges",
                template.Name,
                pass.Template.AllowedIps.Count);
        }

        return true;
    }

    private static bool Due(ClientTemplate template, TimeSpan? olderThan, DateTimeOffset now) =>
        template.Entries.Count > 0
        && (olderThan is null || template.RefreshedUtc is not { } stamp || now - stamp >= olderThan
            || template.DnsSnapshot is { Retry: true } && now - stamp >= TemplateSchedule.Between);
}
