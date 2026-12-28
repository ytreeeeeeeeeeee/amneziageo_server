using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.ClientUpdates;

internal sealed class ClientUpdateSettingsHost : IReleaseSettingsHost
{
    private readonly ConfigStore _configs;
    private readonly ClientUpdateServer _server;
    private readonly ClientUpdateState _state;
    private readonly SubscriptionState _subscriptions;
    private readonly PanelSettings _panel;
    private readonly TransportProxyStore _proxies;

    /// <summary>
    /// ctor
    /// </summary>
    public ClientUpdateSettingsHost(
        ConfigStore configs,
        ClientUpdateServer server,
        ClientUpdateState state,
        SubscriptionState subscriptions,
        PanelSettings panel,
        TransportProxyStore proxies)
    {
        _configs = configs;
        _server = server;
        _state = state;
        _subscriptions = subscriptions;
        _panel = panel;
        _proxies = proxies;
    }

    public async Task<IResult?> ApplyAsync(ClientUpdateSettings draft, CancellationToken ct)
    {
        if ((draft.IsEnabled || !draft.Own || draft.Path.Length != 0) && ClientUpdateRules.Check(draft, _panel) is { } fault)
        {
            return Refuse(fault.Code, fault.Message);
        }

        if (draft.IsEnabled && draft.Own)
        {
            var port = draft.PortOr(_panel.Port);
            var subscription = _subscriptions.Current;
            var subscriptionPath = Head(subscription.Path);
            var path = Head(draft.Path);
            if (subscription.IsEnabled && subscription.Separate && subscription.Port == port
                && string.Equals(subscriptionPath, path, StringComparison.OrdinalIgnoreCase))
            {
                var message = $"the subscriptions answer under '/{path}/' on TCP port {port}";
                return Refuse("updates-path-taken", message);
            }

            var socketPort = port == _panel.Port ? default(int?) : port;
            if (await _configs.SocketUnderAsync(socketPort, draft.Path, ct).ConfigureAwait(false) is { } socket)
            {
                var message = $"the websocket of {socket.Name} comes under '/{ConfigServices.WebSocketPath(socket)}' on TCP port {ConfigServices.Port(socket)}";
                return Refuse("updates-path-taken", message);
            }

            if (await _proxies.UnderAsync(port, draft.Path, null, ct).ConfigureAwait(false) is { } proxy)
            {
                var message = "the path is used by proxy " + proxy.Name;
                return Refuse("updates-path-taken", message);
            }
        }

        ct.ThrowIfCancellationRequested();
        var refused = await _server.ApplyAsync(draft, CancellationToken.None).ConfigureAwait(false);
        if (refused.Length == 0)
        {
            return null;
        }

        if (refused == "updates-download-token")
        {
            return ReleaseSyncConfiguration.InvalidDownloadToken();
        }

        var detail = _state.Detail.Length > 0 ? _state.Detail : "the host did not serve the releases of the client";
        return Refuse(refused, detail);
    }

    private static string Head(string path) => path.Trim('/').Split('/')[0];

    private static IResult Refuse(string code, string message)
    {
        var problem = new Failure(code, message);
        return Results.Json(problem, statusCode: StatusCodes.Status400BadRequest);
    }
}
