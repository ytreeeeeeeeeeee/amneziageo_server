using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Dns;

namespace AmneziaGeo.Server.Api.Status;

internal sealed class ServiceChanges
{
    internal static readonly string[] Interface = [ServiceChecks.Endpoint, ServiceChecks.Subscription, ServiceChecks.Resolver, "routes"];
    internal static readonly string[] Routing = ["routes", ServiceChecks.Resolver];
    internal static readonly string[] Proxy = [ServiceChecks.Proxy, ServiceChecks.Endpoint];
    internal static readonly string[] Panel = ["panel", ServiceChecks.Certificate, ServiceChecks.Endpoint, ServiceChecks.Subscription, ServiceChecks.Proxy, ServiceChecks.Updates];
    internal static readonly string[] Components = [ServiceChecks.Updates, ServiceChecks.Subscription, ServiceChecks.Endpoint, ServiceChecks.Proxy];
    internal static readonly string[] Installation = [.. Components, ServiceChecks.Certificate, ServiceChecks.Resolver, "routes"];
    internal static readonly string[] Subscriptions = [ServiceChecks.Subscription, ServiceChecks.Certificate, ServiceChecks.Endpoint];
    internal static readonly string[] Certificates = [ServiceChecks.Certificate, ServiceChecks.Subscription, ServiceChecks.Proxy, ServiceChecks.Endpoint];
    internal static readonly string[] PanelCertificate = [ServiceChecks.Certificate, ServiceChecks.Subscription];

    private readonly Lock _sync = new();
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(1);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private string[] _running = [];
    private TaskCompletionSource _changed = Signal();
    private long _revision = DateTime.UtcNow.Ticks;
    private TaskCompletionSource<bool>? _completion;

    public string[] Checking
    {
        get
        {
            lock (_sync)
            {
                return [.. _running.Union(_pending)];
            }
        }
    }

    public Task<bool> Request(params string[] kinds)
    {
        lock (_sync)
        {
            var before = _pending.Count;
            _pending.UnionWith(kinds);
            _completion ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            _requests.Writer.TryWrite(true);
            if (_pending.Count != before)
            {
                Notify();
            }

            return _completion.Task;
        }
    }

    public async Task<(string[] Kinds, TaskCompletionSource<bool> Completion)> NextAsync(CancellationToken ct)
    {
        await _requests.Reader.WaitToReadAsync(ct).ConfigureAwait(false);
        lock (_sync)
        {
            _requests.Reader.TryRead(out _);
            _running = [.. _pending];
            _pending.Clear();
            var completion = _completion!;
            _completion = null;
            return (_running, completion);
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            _running = [];
            Notify();
        }
    }

    public void Notify()
    {
        lock (_sync)
        {
            _revision++;
            _changed.TrySetResult();
            _changed = Signal();
        }
    }

    public async IAsyncEnumerable<string> Events([EnumeratorCancellation] CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var (revision, next) = Snapshot();
            yield return revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                await next.WaitAsync(TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                yield break;
            }
        }
    }

    private (long Revision, Task Next) Snapshot()
    {
        lock (_sync)
        {
            return (_revision, _changed.Task);
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal static class ServiceChangeEndpoints
{
    internal static TBuilder Recheck<TBuilder>(this TBuilder endpoints, params string[] kinds)
        where TBuilder : IEndpointConventionBuilder =>
        endpoints.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context).ConfigureAwait(false);
            if (!HttpMethods.IsGet(context.HttpContext.Request.Method)
                && result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 }
                && !context.Arguments.OfType<ConfigRequest>().Any(request => request.Defer))
            {
                var services = context.HttpContext.RequestServices;
                if (kinds.Contains(ServiceChecks.Resolver))
                {
                    services.GetService<ResolverDoors>()?.Invalidate();
                }

                _ = services.GetService<ServiceChanges>()?.Request(kinds);
            }

            return result;
        });
}
