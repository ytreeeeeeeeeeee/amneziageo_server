using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Web;

/// <summary>
/// Refreshes the TLS certificate catalog from the database.
/// </summary>
public sealed class CertificateCatalogRefresh(
    IServiceScopeFactory scopes, CertificateSelection selection, ILogger<CertificateCatalogRefresh> logger) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Updates the active assignments.
    /// </summary>
    public async Task RefreshAsync(CancellationToken ct, bool settle = true)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var scope = scopes.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<CertificateCatalogStore>();
            var rows = await store.ListenerFilesAsync(ct).ConfigureAwait(false);
            var changed = selection.Update(rows.Select(row => row.Binding),
                rows.GroupBy(row => row.Binding.CertificateId).ToDictionary(group => group.Key, group => group.First().Files));
            if (changed && settle && scope.ServiceProvider.GetService<ServiceServer>() is { } services)
            {
                await services.SettleAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await RefreshAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The TLS certificate catalog could not be refreshed");
            }
        }
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }
}
