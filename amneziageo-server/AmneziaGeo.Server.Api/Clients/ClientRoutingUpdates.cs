using System.Collections.Concurrent;
using System.Threading.Channels;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Api.Clients;

public sealed class ClientRoutingUpdates(
    IServiceScopeFactory scopes,
    ClientSignals signals,
    ILogger<ClientRoutingUpdates> logger) : BackgroundService
{
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    private readonly ConcurrentDictionary<(long Config, string Key), byte> _listeners = new();
    private Dictionary<(long Config, string Key), string> _revisions = new();
    private RoutePlan? _applied;

    public void Applied(RoutePlan plan)
    {
        Volatile.Write(ref _applied, plan);
        Refresh();
    }

    public void Refresh() => _requests.Writer.TryWrite(true);

    public string? Revision(TunnelClient client) => Volatile.Read(ref _revisions).GetValueOrDefault(Identity(client));

    public void Note(TunnelClient client, bool listening)
    {
        var key = Identity(client);
        if (listening)
        {
            _listeners.TryAdd(key, 0);
        }
        else
        {
            _listeners.TryRemove(key, out _);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var _ in _requests.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            if (Volatile.Read(ref _applied) is not { } plan)
            {
                continue;
            }

            try
            {
                await NotifyAsync(plan, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "routing revisions could not be refreshed");
            }
        }
    }

    private async Task NotifyAsync(RoutePlan plan, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var configs = await services.GetRequiredService<ConfigStore>().ListAsync(ct).ConfigureAwait(false);
        var clients = await services.GetRequiredService<ClientStore>().ListAsync(ct).ConfigureAwait(false);
        var templates = await services.GetRequiredService<TemplateStore>().EffectiveListAsync(ct).ConfigureAwait(false);
        var presets = await services.GetRequiredService<PresetStore>().ListAsync(ct).ConfigureAwait(false);
        var fingerprint = new ClientRoutingRevision(plan, templates, presets);
        var eligible = clients.Where(client => client.IsEnabled)
            .Join(configs.Where(endpoint => endpoint.IsEnabled), client => client.ConfigId, endpoint => endpoint.Id,
                (client, endpoint) => (Client: client, Endpoint: endpoint)).ToArray();
        var next = eligible.ToDictionary(
            peer => Identity(peer.Client),
            peer => fingerprint.Of(peer.Client, peer.Endpoint));
        var before = Interlocked.Exchange(ref _revisions, next);
        foreach (var key in _listeners.Keys)
        {
            if (!next.ContainsKey(key))
            {
                _listeners.TryRemove(key, out _);
            }
        }

        var changed = eligible.Where(peer =>
        {
            var key = Identity(peer.Client);
            return _listeners.ContainsKey(key) && before.TryGetValue(key, out var previous) && previous != next[key];
        });
        await Parallel.ForEachAsync(changed,
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 8 },
            (peer, token) => signals.SendRoutingAsync(peer.Endpoint, peer.Client, token)).ConfigureAwait(false);
    }

    private static (long Config, string Key) Identity(TunnelClient client) => (client.ConfigId, client.PublicKey);
}
