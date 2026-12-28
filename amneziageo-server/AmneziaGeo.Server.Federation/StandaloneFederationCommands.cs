using System.Globalization;
using System.Text.Json;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Subscriptions;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Api.Federation;

internal static class StandaloneFederationCommands
{
    internal static async Task<int> RunAsync(WebApplication app, string[] args, CancellationToken ct)
    {
        try
        {
            await app.PrepareStandaloneFederationAsync(ct).ConfigureAwait(false);
            var scope = app.Services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var services = scope.ServiceProvider;
                var result = await RunAsync(services, args, ct).ConfigureAwait(false);
                if (result == 0 && services.GetService<FederationChanges>()?.Take() is { Length: > 0 } batch)
                {
                    await services.GetRequiredService<FederationChangeWorker>().DispatchAsync(batch, ct).ConfigureAwait(false);
                }

                return result;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException)
        {
            app.Logger.LogWarning(ex, "Could not read or update federation state");
            return 1;
        }
    }

    private static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var pairing = services.GetRequiredService<FederationPairing>();
        var store = services.GetRequiredService<FederationStore>();
        var options = services.GetRequiredService<StandaloneFederationOptions>();
        if (!FederationProtocol.Known(options.Role))
        {
            return Refuse("Configuration exchange is managed by the AmneziaGeo server.");
        }

        switch (args)
        {
            case ["federation", "invite", var address, var direction]:
                var invitation = await pairing.InviteAsync(new FederationInvitationRequest(
                    address, [new FederationRole(options.Role, direction)]), ct).ConfigureAwait(false);
                return Show(invitation, data => Console.WriteLine(data.Invitation));
            case ["federation", "inspect", var file]:
                return Show(await pairing.InspectAsync(new FederationInspectRequest(await ReadFileAsync(file, ct).ConfigureAwait(false)),
                    ct).ConfigureAwait(false), Print);
            case ["federation", "pair", var address, var direction, var file, .. var requested]:
                if (requested.Length > 1)
                {
                    return Refuse("Specify one component.");
                }

                var role = requested.Length == 1 ? requested[0] : options.Role;
                var paired = await pairing.PairAsync(new FederationPairRequest(await ReadFileAsync(file, ct).ConfigureAwait(false),
                    address, [new FederationRole(role, direction)]), ct, requireSigning: true).ConfigureAwait(false);
                return Show(paired, Print);
            case ["federation", "releases", ("sync" or "status" or "auto" or "manual") and var action]
                when options.Role == "updates":
                var runner = services.GetRequiredService<FederationReleaseRunner>();
                if (action == "sync")
                {
                    await runner.RunAsync(false, ct).ConfigureAwait(false);
                }

                var status = action is "auto" or "manual"
                    ? await runner.SetAsync(action == "auto", ct).ConfigureAwait(false)
                    : await runner.StatusAsync(ct).ConfigureAwait(false);
                Print(status);
                return status is null || action == "sync" && status.Last is { Conflicts: > 0 } or { Failed: > 0 } ? 1 : 0;
            case ["federation", "list"]:
                var sync = services.GetRequiredService<FederationSync>();
                var peers = await store.ListExchangeAsync(ct).ConfigureAwait(false);
                Print(Compare(services, [.. peers.Select(sync.Answer)], ct));
                return 0;
            case ["federation", ("enable" or "disable" or "check") and var command, var id] when Guid.TryParse(id, out var peerId):
                if (await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { } peer)
                {
                    return Refuse("The linked server was not found.");
                }

                if (command == "check")
                {
                    var check = services.GetRequiredService<FederationLinkCheck>();
                    await services.GetRequiredService<FederationSync>().CheckAndRefreshAsync(peerId, check, ct).ConfigureAwait(false);
                }
                else if (!await store.SetEnabledAsync(peerId, peer.Peer.PairedUtc, command == "enable", ct).ConfigureAwait(false))
                {
                    return Refuse("The link was changed or revoked.");
                }

                if (await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { } current)
                {
                    return Refuse("The linked server was not found.");
                }

                if (command != "check")
                {
                    services.GetService<FederationChanges>()?.PolicyChanged(peer, current);
                }

                Print(services.GetRequiredService<FederationSync>().Answer(current));
                return 0;
            case ["federation", "remove", var id] when Guid.TryParse(id, out var peerId):
                return await store.RevokePeerAsync(peerId, ct).ConfigureAwait(false) ? 0 : Refuse("The linked server was not found.");
            case ["federation", "refresh", var id] when Guid.TryParse(id, out var peerId):
                return await RefreshAsync(services, peerId, ct).ConfigureAwait(false);
            case ["federation", "policy", var id, .. var changes] when Guid.TryParse(id, out var peerId):
                return await PolicyAsync(services, peerId, changes, ct).ConfigureAwait(false);
            case ["federation", "recovery-list", var id]
                when options.IsEnabled && options.Role == "subscriptions" && Guid.TryParse(id, out var peerId):
                var recovery = services.GetRequiredService<FederationRecovery>();
                Print(await recovery.ListAsync(peerId, ct, options.Role).ConfigureAwait(false));
                return 0;
            case ["federation", "recovery-approve", var id, var replicaId, var member, var revision, var challenge]
                when options.IsEnabled && options.Role == "subscriptions" && Guid.TryParse(id, out var peerId):
                return await ApproveAsync(services, options.Role, peerId, replicaId, member, revision, challenge, ct).ConfigureAwait(false);
            case ["federation", ("grant" or "grant-public") and var command, var id, var file]
                when options.Role == "subscriptions" && Guid.TryParse(id, out var peerId):
                return await GrantAsync(services, options, peerId, file, ct, command == "grant-public").ConfigureAwait(false);
            case ["federation", ("revoke" or "revoke-public") and var command, var id, var file]
                when options.Role == "subscriptions" && Guid.TryParse(id, out var peerId):
                return await RevokeAsync(services, options.Role, peerId, file, ct, command == "revoke-public").ConfigureAwait(false);
            default:
                var usage = """
                    federation invite <https-address> <send|receive|both>
                    federation inspect <invitation-file>
                    federation pair <https-address> <send|receive|both> <invitation-file> [role]
                    federation list | refresh <peer-id> | remove <peer-id>
                    federation check <peer-id> | enable <peer-id> | disable <peer-id>
                    federation policy <peer-id>
                    federation policy <peer-id> <role> <receive|send|publish-to-clients|own|allow-recovery> <on|off>
                    """;
                if (options.Role == "updates")
                {
                    return Refuse(usage + "\nfederation releases status|sync|auto|manual");
                }

                return Refuse(options.Role != "subscriptions" ? usage
                    : usage + "\nfederation grant|grant-public|revoke|revoke-public <peer-id> <publication-id-file>"
                        + "\nfederation recovery-list <peer-id>"
                        + "\nfederation recovery-approve <peer-id> <replica-id> <member-id|single> <revision> <challenge>");
        }
    }

    private static async Task<int> RefreshAsync(IServiceProvider services, Guid peerId, CancellationToken ct)
    {
        var store = services.GetRequiredService<FederationStore>();
        if (await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { Credentials: not null } state)
        {
            return Refuse("The signed link was not found.");
        }

        var sync = services.GetRequiredService<FederationSync>();
        var refreshed = await sync.RefreshAsync(state, ct).ConfigureAwait(false);
        if (refreshed is null)
        {
            return Refuse("The signed link was not found.");
        }

        Print(Compare(services, [sync.Answer(refreshed)], ct)[0]);
        return refreshed.Error is null ? 0 : 1;
    }

    private static async Task<int> PolicyAsync(IServiceProvider services, Guid peerId, string[] changes, CancellationToken ct)
    {
        var store = services.GetRequiredService<FederationStore>();
        if (await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { } state)
        {
            return Refuse("The linked server was not found.");
        }

        if (changes.Length > 0)
        {
            if (state.PolicyLinkId is not { } linkId)
            {
                return Refuse("The signed link was not found.");
            }

            if (MatchesDirection(state.Policy, changes) is { } matches)
            {
                if (!matches)
                {
                    return Refuse("This setting follows the active direction. Use receive or send to change it.");
                }

                Print(services.GetRequiredService<FederationSync>().Answer(state));
                return 0;
            }

            var policy = EditPolicy(state.Policy, changes)?.ForDirections(state.Peer.RolesJson);
            if (policy is null || !state.Link.Enabled && changes is not [_, "receive" or "send" or "send-catalog", "on"]
                || !await services.GetRequiredService<IFederationAvailability>().AllowsEditAsync(state.Policy, policy, ct)
                    .ConfigureAwait(false))
            {
                return Refuse("The setting is invalid for the linked role or direction.");
            }

            if (!await store.SetPeerPolicyAsync(peerId, linkId, policy, ct).ConfigureAwait(false)
                || await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { } updated)
            {
                return Refuse("The link settings have changed. Read the policy and retry.");
            }

            services.GetService<FederationChanges>()?.PolicyChanged(state, updated);
            state = updated;
        }

        Print(services.GetRequiredService<FederationSync>().Answer(state));
        return 0;
    }

    private static bool? MatchesDirection(FederationPeerPolicy current, string[] changes) =>
        changes switch
        {
            ["--auto"] => true,
            ["--manual"] => !current.AutomaticRefresh,
            [var role, var setting, "on" or "off"] when current.Roles.SingleOrDefault(item => item.Role == role) is { } selected =>
                setting switch
                {
                    "receive-catalog" => selected.ReceiveCatalog == (changes[2] == "on"),
                    "receive-replicas" => selected.ReceiveReplicas == (changes[2] == "on"),
                    "serve-replicas" => selected.ServeReplicas == (changes[2] == "on"),
                    _ => null,
                },
            _ => null,
        };

    private static FederationPeerPolicy? EditPolicy(FederationPeerPolicy current, string[] changes)
    {
        if (changes is not [var role, var setting, var value] || value is not ("on" or "off")
            || current.Roles.SingleOrDefault(item => item.Role == role) is not { } selected)
        {
            return null;
        }

        var enabled = value == "on";
        var edited = setting switch
        {
            "receive" => selected with { ReceiveEnabled = enabled, AllowRecovery = enabled && selected.AllowRecovery },
            "send" or "send-catalog" => selected with { SendCatalog = enabled },
            "publish-to-clients" => selected with { PublishToClients = enabled },
            "own" => selected with { Own = enabled, AllowRecovery = enabled && selected.AllowRecovery },
            "allow-recovery" => selected with { AllowRecovery = enabled },
            _ => null,
        };
        return edited is not null
            ? current with { Roles = [.. current.Roles.Select(item => item.Role == role ? edited : item)] }
            : null;
    }

    private static async Task<int> ApproveAsync(IServiceProvider services, string role, Guid peerId, string replicaId,
        string member, string revision, string challenge, CancellationToken ct)
    {
        var memberId = member == "single" ? default(long?)
            : long.TryParse(member, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
        var issued = await services.GetRequiredService<FederationRecovery>()
            .IssueAsync(peerId, replicaId, memberId, revision, challenge, ct, role).ConfigureAwait(false);
        if (issued is null)
        {
            return Refuse("The selected configuration cannot be recovered.");
        }

        Print(issued);
        return 0;
    }

    private static FederationPeerAnswer[] Compare(IServiceProvider services, FederationPeerAnswer[] peers, CancellationToken ct) =>
        services.GetService<StandaloneUpdateCatalog>() is { } updates ? updates.Compare(peers, ct) : peers;

    private static async Task<int> GrantAsync(IServiceProvider services, StandaloneFederationOptions options, Guid peerId,
        string file, CancellationToken ct, bool publicOnly)
    {
        var store = services.GetRequiredService<FederationStore>();
        if (!options.IsEnabled
            || await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || !FederationReplicaSync.CanSendPublic(state, options.Role)
            || !publicOnly && !FederationReplicaSync.CanSendOriginals(state, options.Role)
            || FederationProtocol.Address(state.Peer.HttpsAddress) is not { } address)
        {
            return Refuse(publicOnly
                ? "The signed link does not allow sending publications in this direction."
                : "The signed link does not allow sending originals. Check the role direction and ownership setting.");
        }

        var id = await ReadFileAsync(file, ct).ConfigureAwait(false);
        var publications = services.GetRequiredService<SubscriptionPublications>();
        if (!ClientRules.IsSubscription(id)
            || await publications.ReadPublicationAsync(id, ct).ConfigureAwait(false) is not { IsEnabled: true, Configs.Count: > 0 } publication)
        {
            return Refuse("The enabled local publication was not found.");
        }

        if (StandaloneFederationSource.Document(string.Empty, publication, publicOnly) is null)
        {
            return Refuse("The publication contains an invalid or oversized configuration.");
        }

        var grants = services.GetRequiredService<StandaloneFederationGrants>();
        var token = await grants.MintAsync(peerId, link.LinkId, id, ct, publicOnly).ConfigureAwait(false);
        if (token is null)
        {
            return Refuse("The grant already exists or could not be added.");
        }

        services.GetService<FederationChanges>()?.Selected(peerId, link.LinkId, options.Role);
        if (publicOnly)
        {
            Console.WriteLine(new Uri(address, $"api/federation/public/{options.Role}/{token}").AbsoluteUri);
        }
        else
        {
            Console.WriteLine(new Uri(address, $"api/federation/subscriptions/{token}").AbsoluteUri);
        }

        return 0;
    }

    private static async Task<int> RevokeAsync(IServiceProvider services, string role, Guid peerId, string file, CancellationToken ct, bool publicOnly)
    {
        var store = services.GetRequiredService<FederationStore>();
        if (await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || !FederationReplicaSync.CanSendPublic(state, role))
        {
            return Refuse("The signed link does not allow sending publications.");
        }

        var id = await ReadFileAsync(file, ct).ConfigureAwait(false);
        var grants = services.GetRequiredService<StandaloneFederationGrants>();
        if (!ClientRules.IsSubscription(id) || !await grants.RevokeAsync(peerId, link.LinkId, id, ct, publicOnly).ConfigureAwait(false))
        {
            return Refuse("The publication grant was not found.");
        }

        services.GetService<FederationChanges>()?.Selected(peerId, link.LinkId, role);
        return 0;
    }

    private static async Task<string> ReadFileAsync(string path, CancellationToken ct)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 4096)
        {
            return string.Empty;
        }

        using var text = new StreamReader(file);
        return (await text.ReadToEndAsync(ct).ConfigureAwait(false)).Trim();
    }

    private static int Show<T>(FederationAction<T> result, Action<T> success) where T : class
    {
        if (result.Data is null)
        {
            return Refuse(result.Fault?.Message ?? "The federation operation could not be completed.");
        }

        success(result.Data);
        return 0;
    }

    private static void Print<T>(T data) => Console.WriteLine(JsonSerializer.Serialize(data, FederationProtocol.Json));

    private static int Refuse(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
