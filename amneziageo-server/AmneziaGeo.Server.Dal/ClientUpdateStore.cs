using System.Text.Json;
using AmneziaGeo.Server.Core.Panel;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Reads and saves the settings of the releases of the client.
/// </summary>
public sealed class ClientUpdateStore
{
    public string DatabaseFile => _db.Database.GetDbConnection().DataSource;

    private const long Row = 1;

    private readonly AppDbContext _db;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public ClientUpdateStore(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns the settings the releases are served with, the ones they start with when there are none.
    /// </summary>
    public async Task<ClientUpdateSettings> ReadAsync(CancellationToken ct)
    {
        var current = await ReadWithSyncAsync(ct).ConfigureAwait(false);
        return current.Settings;
    }

    public async Task<(ClientUpdateSettings Settings, string? Sync)> ReadWithSyncAsync(CancellationToken ct)
    {
        var held = await _db.ClientUpdates.AsNoTracking().FirstOrDefaultAsync(row => row.Id == Row, ct).ConfigureAwait(false);
        var settings = held is null ? ClientUpdateDefaults.Settings : Read(held);
        return (settings, held?.ReleaseSyncJson);
    }

    /// <summary>
    /// Saves the settings of the releases.
    /// </summary>
    public async Task<ClientUpdateSettings> SaveAsync(
        ClientUpdateSettings settings,
        CancellationToken ct,
        string? synchronization = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var held = await _db.ClientUpdates.FirstOrDefaultAsync(row => row.Id == Row, ct).ConfigureAwait(false);
        if (held is null)
        {
            held = new ClientUpdateEntity { Id = Row };
            _db.Add(held);
        }

        Write(held, settings);
        if (synchronization is not null)
        {
            held.ReleaseSyncJson = synchronization;
        }

        held.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return Read(held);
    }

    private static string? DownloadHash(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("DownloadTokenHash", out var hash) ? hash.GetString() : null;
    }

    private static ClientUpdateSettings Read(ClientUpdateEntity row) => new()
    {
        IsEnabled = row.IsEnabled,
        LinkedOnly = row.LinkedOnly,
        DownloadTokenHash = DownloadHash(row.ReleaseSyncJson),
        Source = row.Source.Length > 0 ? row.Source : ClientUpdateDefaults.Own,
        Address = row.Address,
        Token = row.Token,
        Directory = row.Directory,
        Port = row.Port,
        Path = row.Path,
        Default = row.IsDefault,
        AdditionalSources = JsonSerializer.Deserialize<ClientUpdateSource[]>(row.AdditionalSourcesJson) is { Length: > 0 } sources ? sources : [],
    };

    private static void Write(ClientUpdateEntity row, ClientUpdateSettings settings)
    {
        row.IsEnabled = settings.IsEnabled;
        row.LinkedOnly = settings.LinkedOnly;
        row.Source = settings.Source;
        row.Address = settings.Address;
        row.Token = settings.Token;
        row.Directory = settings.Directory;
        row.Port = settings.Port;
        row.Path = settings.Path;
        row.IsDefault = settings.Default;
        row.AdditionalSourcesJson = JsonSerializer.Serialize(settings.AdditionalSources);
    }
}
