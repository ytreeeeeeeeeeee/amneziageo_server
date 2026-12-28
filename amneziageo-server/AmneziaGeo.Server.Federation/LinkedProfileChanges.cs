using AmneziaGeo.Server.Subscriptions;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class LinkedProfileChanges
{
    private const int MaxWaiters = 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(25);
    private readonly Lock _gate = new();
    private readonly Dictionary<TaskCompletionSource<bool>, Guid> _waiting = [];
    private readonly SemaphoreSlim _readers = new(8);

    internal SubscriptionChanges Subscriptions { get; } = new();

    internal int Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count;
            }
        }
    }

    internal void Received(Guid issuer)
    {
        Recheck(issuer);
    }

    internal void Recheck(Guid issuer)
    {
        Subscriptions.Published();
        lock (_gate)
        {
            foreach (var (notice, sender) in _waiting)
            {
                if (sender == issuer)
                {
                    notice.TrySetResult(true);
                }
            }
        }
    }

    internal static async Task<IResult> WatchAsync(
        FederationSignedMessage request,
        HttpContext http,
        [FromServices] LinkedProfileChanges changes,
        IServiceScopeFactory scopes,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var tags = http.Request.Headers.IfNoneMatch;
        if (!http.Request.IsHttps || request.SenderId == Guid.Empty || tags.Count != 1
            || tags[0] is not { Length: 66 } tag || tag[0] != '"' || tag[^1] != '"')
        {
            return Results.NotFound();
        }

        var digest = tag[1..^1];
        if (!digest.All(char.IsAsciiHexDigitLower))
        {
            return Results.NotFound();
        }

        var started = time.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var notice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (changes._gate)
            {
                if (changes._waiting.Count >= MaxWaiters)
                {
                    return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                }

                changes._waiting.Add(notice, request.SenderId);
            }

            try
            {
                var member = await changes.ReadAsync(request, scopes, time, ct).ConfigureAwait(false);
                var now = time.GetUtcNow();
                if (member is null || member.Value.Expires <= now.UtcTicks)
                {
                    return Results.NotFound();
                }

                var remaining = Lifetime - time.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    return Results.NoContent();
                }

                if (notice.Task.IsCompleted)
                {
                    continue;
                }

                if (member.Value.Digest != digest)
                {
                    return Results.Json(member.Value.Proof, FederationProtocol.Json);
                }

                http.Features.Get<ReleaseProfileSlot>()?.Invoke();
                var validFor = TimeSpan.FromTicks(member.Value.Expires - now.UtcTicks);
                var delay = remaining < validFor ? remaining : validFor;
                using var expiry = time.CreateTimer(_ => notice.TrySetResult(false), null, delay, Timeout.InfiniteTimeSpan);
                if (!await notice.Task.WaitAsync(ct).ConfigureAwait(false))
                {
                    return validFor <= remaining ? Results.NotFound() : Results.NoContent();
                }
            }
            finally
            {
                lock (changes._gate)
                {
                    changes._waiting.Remove(notice);
                }
            }
        }
    }

    private async Task<(FederationSignedMessage Proof, string Digest, long Expires)?> ReadAsync(
        FederationSignedMessage request,
        IServiceScopeFactory scopes,
        TimeProvider time,
        CancellationToken ct)
    {
        await _readers.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var signed = await LinkedProfileAccess.CurrentMemberAsync(request, scopes, time, ct).ConfigureAwait(false);
            return signed is { Profile.Proof: { } proof } member ? (proof, member.Stamp.Digest, member.Expires) : null;
        }
        finally
        {
            _readers.Release();
        }
    }
}
