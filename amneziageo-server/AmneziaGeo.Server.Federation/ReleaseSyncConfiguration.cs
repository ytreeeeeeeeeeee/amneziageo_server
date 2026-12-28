using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record ReleaseSyncSetting(
    bool Automatic,
    GitHubReleaseSource[]? Github = null,
    bool? LinkedOnly = null,
    string? DownloadToken = null)
{
    public override string ToString() => nameof(ReleaseSyncSetting);
}

internal sealed record ReleaseSyncStatus(
    bool Automatic,
    string[] Sources,
    bool Running,
    FederationReleaseResult? Last,
    GitHubReleaseSource[] Github,
    bool Available,
    bool LinkedOnly = false,
    ReleasePreset? Preset = null,
    bool CanCancel = false,
    bool Cancelled = false,
    bool HasDownloadToken = false)
{
    public ReleaseItemStatus[] Items { get; init; } = [];
}

internal sealed record ReleaseLinkedSetting(
    string Id,
    bool? Enabled = null,
    bool? Automatic = null,
    bool Remove = false);

internal sealed record ReleaseSyncOptions(
    bool Automatic,
    GitHubReleaseSource[] Github,
    Dictionary<string, string>? ProtectedTokens = null,
    string? DownloadTokenHash = null,
    Dictionary<Guid, bool>? LinkedAutomatic = null,
    bool? LinkedDefault = null)
{
    internal bool Scheduled => (LinkedDefault ?? Automatic) || Github.Any(source => source.Enabled && (source.Automatic ?? Automatic))
        || LinkedAutomatic?.ContainsValue(true) == true;

    internal bool Auto(Guid id) => LinkedAutomatic?.TryGetValue(id, out var value) == true
        ? value : LinkedDefault ?? Automatic;
}

internal interface IReleaseSettingsHost
{
    Task<IResult?> ApplyAsync(ClientUpdateSettings settings, CancellationToken ct);
}

internal sealed class ReleaseSyncConfiguration
{
    internal const string Official = "https://github.com/ytreeeeeeeeeeee/amneziageo";
    private const int SourceLimit = 8;
    private readonly ClientUpdateStore _store;
    private readonly IDataProtector _credentials;
    private readonly Func<ReleaseStore?> _releases;
    private readonly ReleaseSyncState _state;
    private readonly ILogger<ReleaseSyncConfiguration> _logger;
    private readonly IReleaseSettingsHost? _host;

    /// <summary>
    /// ctor
    /// </summary>
    public ReleaseSyncConfiguration(
        IDataProtectionProvider protection,
        ClientUpdateStore store,
        Func<ReleaseStore?> releases,
        ReleaseSyncState state,
        ILogger<ReleaseSyncConfiguration> logger,
        IReleaseSettingsHost? host = null)
    {
        _store = store;
        _credentials = protection.CreateProtector("AmneziaGeo.ReleaseSource.Token.v1");
        _releases = releases;
        _state = state;
        _logger = logger;
        _host = host;
    }

    internal async Task<ReleaseSyncOptions> ReadAsync(CancellationToken ct)
    {
        var current = await _store.ReadWithSyncAsync(ct).ConfigureAwait(false);
        return Options(current.Sync);
    }

    private ReleaseSyncOptions Options(string? json)
    {
        if (json is not null)
        {
            var stored = JsonSerializer.Deserialize<ReleaseSyncOptions>(json)
                ?? throw new InvalidDataException("Invalid release synchronization settings.");
            if (stored.ProtectedTokens is { } tokens)
            {
                foreach (var (index, source) in stored.Github.Index())
                {
                    if (tokens.TryGetValue(source.Url, out var encrypted))
                    {
                        var protector = _credentials.CreateProtector(source.Url);
                        var token = protector.Unprotect(encrypted);
                        stored.Github[index] = source with { Token = token };
                    }
                }
            }

            return stored;
        }

        var local = _releases();
        if (local is null)
        {
            return new ReleaseSyncOptions(false, []);
        }

        var flag = Path.Combine(local.Directory, ".federation-auto-sync");
        var automatic = new FileInfo(flag) is { Exists: true, LinkTarget: null };
        return new ReleaseSyncOptions(automatic, []);
    }

    internal async Task<IResult?> ChangeAsync(
        ReleaseSyncSetting? update,
        ReleasePreset? confirmed,
        CancellationToken ct)
    {
        if (!_state.Start())
        {
            return Busy();
        }

        var wake = false;
        try
        {
            var (held, json) = await _store.ReadWithSyncAsync(ct).ConfigureAwait(false);
            var options = Options(json);
            var before = options;
            var next = held;
            if (update is not null)
            {
                if (_releases() is null && (update.Github is null || update.LinkedOnly is not null))
                {
                    return Failure("updates-off", "The local update server is unavailable.", 409);
                }

                if (update.LinkedOnly is { } linkedOnly)
                {
                    if (_host is not null)
                    {
                        return InvalidSource();
                    }

                    next = held with { LinkedOnly = linkedOnly };
                }

                if (update.DownloadToken is { } readToken)
                {
                    if (_releases() is null || !ValidToken(readToken) || readToken.Length > 0 && readToken == held.Token)
                    {
                        return InvalidDownloadToken();
                    }

                    var hash = ReleaseStore.DownloadHash(readToken);
                    next = next with { DownloadTokenHash = hash };
                    options = options with { DownloadTokenHash = hash };
                }

                var sources = update.Github ?? options.Github;
                if (Normalize(sources, options.Github) is not { } valid || valid.Count(source => source.IsDefault) > 1)
                {
                    return InvalidSource();
                }

                if (update.Github is null && update.Automatic != options.Automatic)
                {
                    options = options with { LinkedDefault = null, LinkedAutomatic = null };
                    valid = valid.Select(source => source with { Automatic = null }).ToArray();
                }

                options = options with { Automatic = update.Automatic, Github = valid };
            }
            else
            {
                var preset = Preset();
                if (confirmed?.Source is not { Kind: "github" } input || confirmed.Automatic != preset.Automatic
                    || input.Url != preset.Source.Url || input.Stable != preset.Source.Stable || input.Beta != preset.Source.Beta)
                {
                    return Failure("updates-preset-changed", "The default source has changed. Check its settings again.", 409);
                }

                if (options.Github.Length >= SourceLimit || !ValidToken(input.Token)
                    || options.Github.Any(source => source.IsDefault || source.Url == input.Url))
                {
                    return InvalidSource();
                }

                var automatic = options.Github.Length == 0 ? preset.Automatic : options.Automatic;
                var source = preset.Source with
                {
                    IsDefault = true,
                    Automatic = preset.Automatic == automatic ? null : preset.Automatic,
                    Token = input.Token,
                };
                options = options with
                {
                    LinkedDefault = options.LinkedDefault ?? options.Automatic,
                    Automatic = automatic,
                    Github = [.. options.Github, source],
                };
                if (_host is not null && _releases() is null)
                {
                    next = LocalDefaults(held);
                }
            }

            var serialized = Serialize(options);
            if (json == serialized && next == held && (update is not null || _releases() is not null))
            {
                return null;
            }

            var apply = _host is not null && next != held;
            if (apply && await _host!.ApplyAsync(next, ct).ConfigureAwait(false) is { } problem)
            {
                return problem;
            }

            try
            {
                await _store.SaveAsync(next, CancellationToken.None, serialized).ConfigureAwait(false);
            }
            catch (Exception ex) when (apply)
            {
                _logger.LogError(ex, "Could not save release synchronization settings");
                if (await _host!.ApplyAsync(held, CancellationToken.None).ConfigureAwait(false) is not null)
                {
                    _logger.LogError("Could not restore the previous update server");
                }

                throw;
            }

            if (_host is null && _releases() is { } standalone)
            {
                standalone.SetDownloadTokenHash(next.DownloadTokenHash);
                standalone.LinkedOnly = next.LinkedOnly;
            }

            _state.SettingsChanged(before, options);
            wake = update?.DownloadToken is null && options.Scheduled && _releases() is not null;
            return null;
        }
        finally
        {
            _state.Finish();
            if (wake)
            {
                _state.Wake();
            }
        }
    }

    internal async Task<IResult?> ChangeLinkedAsync(
        ReleaseLinkedSetting update,
        ReleaseLinkedSources links,
        CancellationToken ct)
    {
        var fields = (update.Enabled.HasValue ? 1 : 0) + (update.Automatic.HasValue ? 1 : 0) + (update.Remove ? 1 : 0);
        if (!Guid.TryParseExact(update.Id, "N", out var id) || fields != 1)
        {
            return InvalidSource();
        }

        if (!_state.Start())
        {
            return Busy();
        }

        var wake = false;
        try
        {
            var peers = await links.ListAsync(ct).ConfigureAwait(false);
            if (peers.SingleOrDefault(item => item.Id == id) is not { } peer)
            {
                return Results.NotFound();
            }

            var (held, json) = await _store.ReadWithSyncAsync(ct).ConfigureAwait(false);
            var options = Options(json);
            var automatic = options.LinkedAutomatic ?? [];
            if (update.Automatic is { } value)
            {
                if (!peer.Enabled || !peer.Receive)
                {
                    return Failure("updates-source-disabled", "The source does not supply updates.", 409);
                }

                automatic[id] = value;
                wake = value;
            }
            else
            {
                var problem = await links.ChangeAsync(id, update.Enabled, update.Remove, ct).ConfigureAwait(false);
                if (problem is not null)
                {
                    return problem;
                }

                wake = update.Enabled == true && peer.Receive && options.Auto(id);
            }

            if (update.Automatic.HasValue || update.Remove && automatic.Remove(id))
            {
                var next = options with { LinkedAutomatic = automatic };
                var serialized = Serialize(next);
                await _store.SaveAsync(held, CancellationToken.None, serialized).ConfigureAwait(false);
            }

            if (update.Remove)
            {
                var key = id.ToString("N");
                _state.Forget(key);
            }

            _state.Invalidate();
            return null;
        }
        finally
        {
            _state.Finish();
            if (wake && _releases() is not null)
            {
                _state.Wake();
            }
        }
    }

    private static ClientUpdateSettings LocalDefaults(ClientUpdateSettings held)
    {
        var local = held.Own ? held : ClientUpdateDefaults.Settings;
        var path = local.Path.Length > 0 ? local.Path : PanelDefaults.FreshPath();
        var token = local.Token.Length > 0 ? local.Token : UpdateToken.Make();
        return local with
        {
            IsEnabled = true,
            Default = true,
            Address = string.Empty,
            Path = path,
            Token = token,
            LinkedOnly = held.LinkedOnly,
            DownloadTokenHash = held.DownloadTokenHash,
            AdditionalSources = held.AdditionalSources,
        };
    }

    internal ReleasePreset Preset()
    {
        var directory = _host is null ? _releases()?.Directory : Path.GetDirectoryName(_store.DatabaseFile);
        return ReleasePreset.Read(directory);
    }

    private string Serialize(ReleaseSyncOptions options)
    {
        var tokens = new Dictionary<string, string>();
        foreach (var source in options.Github)
        {
            if (source.Token is { Length: > 0 } token)
            {
                var protector = _credentials.CreateProtector(source.Url);
                tokens[source.Url] = protector.Protect(token);
            }
        }

        var stored = options with { ProtectedTokens = tokens.Count == 0 ? null : tokens };
        return JsonSerializer.Serialize(stored);
    }

    private static bool ValidToken(string? value) =>
        value is null || value.Length <= 4096 && value.All(c => c is >= '!' and <= '~');

    internal static IResult InvalidDownloadToken() =>
        Failure("updates-download-token", "Use a separate download token without spaces.", 400);

    private static GitHubReleaseSource[]? Normalize(
        GitHubReleaseSource[] sources,
        GitHubReleaseSource[] previous)
    {
        if (sources.Length > SourceLimit)
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<GitHubReleaseSource>();
        foreach (var source in sources)
        {
            if (source is null || !source.Stable && !source.Beta || !ValidToken(source.Token))
            {
                return null;
            }

            var url = source.Kind switch
            {
                "github" => GitHubReleaseSource.Normalize(source.Url),
                "server" => ServerReleaseFeed.Normalize(source.Url),
                _ => null,
            };
            if (url is null || !names.Add(url))
            {
                return null;
            }

            var held = previous.FirstOrDefault(item => item.Url == url && item.Kind == source.Kind);
            var token = source.Token ?? held?.Token;
            var normalized = source with
            {
                Url = url,
                IsDefault = held?.IsDefault == true,
                Token = token is { Length: > 0 } ? token : null,
            };
            result.Add(normalized);
        }

        return [.. result];
    }

    internal static IResult Busy() =>
        Failure("updates-sync-busy", "Release synchronization is busy.", 409);

    private static IResult InvalidSource() =>
        Failure("updates-github-source", "Select a channel and up to eight distinct release sources.", 400);

    private static IResult Failure(string code, string message, int status)
    {
        var error = new UpdateFailure(code, message);
        return Results.Json(error, statusCode: status);
    }
}
