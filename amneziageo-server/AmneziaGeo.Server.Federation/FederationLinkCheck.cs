using System.Net;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationProbe(string LinkId, FederationSignedMessage Request);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationPulse(string Purpose, Guid SenderId, Guid RecipientId, string LinkId, string Nonce,
    DateTimeOffset SentAt, string State);

internal sealed class FederationLinkCheck(FederationStore store, IFederationTransport transport,
    FederationSignatures signatures, TimeProvider time)
{
    private const string Purpose = "link-status-v1";

    internal async Task<FederationSignedMessage?> ReplyAsync(FederationProbe probe, CancellationToken ct)
    {
        if (probe.Request is not { SenderId: var sender } || sender == Guid.Empty || !FederationProtocol.ValidToken(probe.LinkId)
            || await store.ProbeReplyAsync(sender, probe.LinkId, ct).ConfigureAwait(false) is not { } pair
            || signatures.VerifyDocument<FederationPulse>(probe.Request, pair.Key, 1024) is not
                { Purpose: Purpose, State: "check" } message
            || message.SenderId != sender || message.LinkId != probe.LinkId || !FederationSignatures.ValidNonce(message.Nonce)
            || !FederationSignatures.Fresh(message.SentAt, time.GetUtcNow())
            || message.RecipientId != await store.GetIdentityAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        if (pair.Status == "online"
            && await store.ProbeTargetAsync(sender, ct).ConfigureAwait(false) is { Consumer: false } target
            && target.Credentials.LinkId == probe.LinkId)
        {
            await store.SaveCheckAsync(target, "online", time.GetUtcNow(), ct).ConfigureAwait(false);
        }

        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var reply = new FederationPulse(Purpose, identity.ServerId, sender, probe.LinkId, message.Nonce,
            time.GetUtcNow(), pair.Status);
        return FederationSignatures.SignDocument(identity, reply);
    }

    internal async Task CheckAsync(Guid peerId, CancellationToken ct, bool scheduled = false)
    {
        if (await store.ProbeTargetAsync(peerId, ct).ConfigureAwait(false) is not { } target || scheduled && !target.Consumer)
        {
            return;
        }

        var started = time.GetUtcNow();
        var result = await SendAsync(target, started, ct).ConfigureAwait(false);
        await store.SaveCheckAsync(target, result, started, ct).ConfigureAwait(false);
    }

    private async Task<string> SendAsync(FederationProbeTarget target, DateTimeOffset now, CancellationToken ct)
    {
        if (FederationProtocol.Address(target.Address) is not { } address)
        {
            return "offline";
        }

        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var link = target.Credentials;
        var nonce = FederationSignatures.NewNonce();
        var question = new FederationPulse(Purpose, identity.ServerId, target.PeerId, link.LinkId, nonce, now, "check");
        var probe = new FederationProbe(link.LinkId, FederationSignatures.SignDocument(identity, question));
        var answer = await transport.CallAsync<FederationSignedMessage>(address, "check", null, probe, ct).ConfigureAwait(false);
        if (answer?.Status == HttpStatusCode.NotFound)
        {
            return "unsupported";
        }

        return answer is { Status: HttpStatusCode.OK, Data: { } signed } && signed.SenderId == target.PeerId
            && signatures.VerifyDocument<FederationPulse>(signed, link.PeerKey, 1024) is { Purpose: Purpose } reply
            && reply.RecipientId == identity.ServerId && reply.SenderId == target.PeerId && reply.LinkId == link.LinkId
            && reply.Nonce == nonce && FederationSignatures.Fresh(reply.SentAt, time.GetUtcNow())
            && reply.State is "online" or "disabled" or "revoked" ? reply.State : "offline";
    }
}

internal sealed class FederationCheckWorker(IServiceScopeFactory scopes, TimeProvider time,
    ILogger<FederationCheckWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await RefreshDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Checking linked servers failed");
            }
        }
    }

    internal async Task RefreshDueAsync(CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var store = scope.ServiceProvider.GetRequiredService<FederationStore>();
            var due = await store.DueChecksAsync(time.GetUtcNow().AddSeconds(-30), 32, ct).ConfigureAwait(false);
            var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
            await Parallel.ForEachAsync(due, options, CheckAsync).ConfigureAwait(false);
        }
    }

    private async ValueTask CheckAsync(Guid peerId, CancellationToken ct)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<FederationLinkCheck>().CheckAsync(peerId, ct, scheduled: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Checking linked server {PeerId} failed", peerId);
        }
    }
}
