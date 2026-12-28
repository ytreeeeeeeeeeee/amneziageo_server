using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AmneziaGeo.Server.Subscriptions;

/// <summary>
/// Signals a change in the contents of a native subscription.
/// </summary>
public sealed class SubscriptionChanges
{
    private const int MaxWatchers = 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(25);
    private readonly SemaphoreSlim _readers = new(8);
    private readonly TimeProvider _time;
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _watchers;

    /// <summary>
    /// ctor
    /// </summary>
    public SubscriptionChanges(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Wakes subscribers after a publication.
    /// </summary>
    public void Published()
    {
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _next, next).TrySetResult();
    }

    /// <summary>
    /// Returns the current revision when the authorized feed changes.
    /// </summary>
    public async Task WatchAsync(
        HttpContext context,
        Func<CancellationToken, Task<string?>> read)
    {
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        var tags = context.Request.Headers.IfNoneMatch;
        if (!context.Request.IsHttps || !HttpMethods.IsHead(context.Request.Method) || tags.Count != 1
            || tags[0] is not { Length: 34 } tag || tag[0] != '"' || tag[^1] != '"'
            || !tag[1..^1].All(char.IsAsciiHexDigitLower))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (Interlocked.Increment(ref _watchers) > MaxWatchers)
        {
            Interlocked.Decrement(ref _watchers);
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }

        try
        {
            var ct = context.RequestAborted;
            var stopping = context.RequestServices?.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? default;
            var started = _time.GetTimestamp();
            var known = tag[1..^1];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (stopping.IsCancellationRequested)
                {
                    response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return;
                }

                var notice = Volatile.Read(ref _next).Task;
                var revision = await ReadAsync(read, ct).ConfigureAwait(false);
                if (revision is null)
                {
                    response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                var remaining = Lifetime - _time.GetElapsedTime(started);
                if (notice.IsCompleted && remaining > TimeSpan.Zero)
                {
                    continue;
                }

                if (revision != known || remaining <= TimeSpan.Zero)
                {
                    SubscriptionAnswer.WriteRevision(context, revision);
                    response.StatusCode = revision == known ? StatusCodes.Status304NotModified : StatusCodes.Status200OK;
                    return;
                }

                context.Features.Get<ReleaseProfileSlot>()?.Invoke();
                using var expiry = CancellationTokenSource.CreateLinkedTokenSource(ct, stopping);
                var deadline = Task.Delay(remaining, _time, expiry.Token);
                await Task.WhenAny(notice, deadline).ConfigureAwait(false);
                await expiry.CancelAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _watchers);
        }
    }

    private async Task<string?> ReadAsync(
        Func<CancellationToken, Task<string?>> read,
        CancellationToken ct)
    {
        await _readers.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await read(ct).ConfigureAwait(false);
        }
        finally
        {
            _readers.Release();
        }
    }
}
