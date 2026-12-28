using System.Security.Claims;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Geo.Files;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Wires the database, the identity stores and the built in role together.
/// </summary>
public static class ServerDatabase
{
    /// <summary>
    /// Environment variable that moves the database off its default path.
    /// </summary>
    public const string PathVariable = "AMNEZIAGEO_DB";

    private const string DefaultFile = "/var/lib/amneziageo-server/server.db";

    /// <summary>
    /// Returns the path the server keeps its database at.
    /// </summary>
    public static string DefaultPath() =>
        Environment.GetEnvironmentVariable(PathVariable) is { Length: > 0 } set ? set : DefaultFile;

    /// <summary>
    /// Registers the database, the identity stores and the account services.
    /// </summary>
    public static IServiceCollection AddServerDatabase(this IServiceCollection services, string path, AuthOptions options, string? geoPath = null)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        services.AddDbContext<AppDbContext>(builder => builder
            .UseSqlite($"Data Source={path}"));
        services.AddSingleton(_ => new DatabaseVersion(path));

        services.TryAddSingleton(options);
        services.AddIdentityCore<AppUser>(identity =>
            {
                identity.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyz0123456789._-";
                identity.User.RequireUniqueEmail = false;
                identity.Tokens.PasswordResetTokenProvider = nameof(PasswordChangeTokens);
                identity.Password.RequiredLength = options.MinimumPasswordLength;
                identity.Password.RequireDigit = false;
                identity.Password.RequireLowercase = false;
                identity.Password.RequireUppercase = false;
                identity.Password.RequireNonAlphanumeric = false;
                identity.Lockout.AllowedForNewUsers = true;
                identity.Lockout.MaxFailedAccessAttempts = options.FailedAttempts;
                identity.Lockout.DefaultLockoutTimeSpan = options.LockDuration;
            })
            .AddTokenProvider<PasswordChangeTokens>(nameof(PasswordChangeTokens))
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<AppDbContext>();

        services.AddScoped<AccessResolver>();
        services.AddScoped<AccountManager>();
        services.AddScoped<RoleCatalog>();
        services.AddSingleton<IGeoFileStore>(new DiskGeoFiles(geoPath ?? DiskGeoFiles.PathNear(path)));
        services.AddScoped<ConfigStore>();
        services.AddScoped<ConfigDraftStore>();
        services.AddScoped<ClientStore>();
        services.AddScoped<TrafficStore>();
        services.AddScoped<TrafficPeriodStore>();
        services.AddScoped<GeoStore>();
        services.AddSingleton<IOutboundEntityFactory, LocalOutboundEntityFactory>();
        services.AddSingleton<IOutboundEntityFactory, InterfaceOutboundEntityFactory>();
        services.AddSingleton<IOutboundEntityFactory, AwgOutboundEntityFactory>();
        services.AddScoped<OutboundStore>();
        services.AddScoped<FederationStore>();
        services.AddScoped<RouteStore>();
        services.AddScoped<TrafficRuleStore>();
        services.AddScoped<BalanceStore>();
        services.AddScoped<DnsStore>();
        services.AddScoped<DnsStandingStore>();
        services.AddScoped<StandInStore>();
        services.AddScoped<AccessStore>();
        services.AddScoped<PanelStore>();
        services.AddScoped<CertificateCatalogStore>();
        services.AddScoped<TermsStore>();
        services.AddScoped<TemplateStore>();
        services.AddScoped<TransportProxyStore>();
        services.AddScoped<PresetStore>();
        services.AddScoped<RoutingDefaultsStore>();
        services.AddScoped<SubscriptionStore>();
        services.AddScoped<ClientUpdateStore>();
        services.AddScoped<DatabaseBackup>();
        services.AddScoped<IRefreshTokens, RefreshTokenStore>();
        services.AddScoped<IApiTokens, ApiTokenStore>();
        services.AddScoped<IAuditLog, AuditStore>();
        services.AddScoped<LoginService>();
        services.AddScoped<ApiTokenManager>();

        return services;
    }

    /// <summary>
    /// Brings the schema up to date, moves the client addresses of the rules over to the clients, hides the files of
    /// the database from other users, puts the built in role in place and parts the endpoints that share the path of
    /// their websocket on one TCP port.
    /// </summary>
    public static async Task PrepareAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var database = db.Database;
        var loggers = scope.ServiceProvider.GetRequiredService<ILoggerFactory>();
        var existed = File.Exists(database.GetDbConnection().DataSource);
        var pending = await database.GetPendingMigrationsAsync(ct).ConfigureAwait(false);
        if (pending.Any(name => (name.EndsWith("_RoutingTable", StringComparison.Ordinal) || name.EndsWith("_DnsRouting", StringComparison.Ordinal) || name.EndsWith("_RoutingModel", StringComparison.Ordinal) || name.EndsWith("_RoutingRows", StringComparison.Ordinal)))
            && existed)
        {
            var backup = await scope.ServiceProvider.GetRequiredService<DatabaseBackup>().CopyAsync(ct).ConfigureAwait(false);
            loggers.CreateLogger(typeof(ServerDatabase).FullName!).LogInformation("routing upgrade backup: {Path}", backup);
        }

        await database.MigrateAsync(ct).ConfigureAwait(false);
        var moves = await db.AloneAsync(() => RuleSources.MoveAsync(db, ct), ct).ConfigureAwait(false);
        DatabaseFiles.Hide(database.GetDbConnection().DataSource, loggers.CreateLogger(typeof(DatabaseFiles).FullName!));
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        var geo = scope.ServiceProvider.GetRequiredService<GeoStore>();
        var outbounds = scope.ServiceProvider.GetRequiredService<OutboundStore>();
        var templates = scope.ServiceProvider.GetRequiredService<TemplateStore>();
        var configs = scope.ServiceProvider.GetRequiredService<ConfigStore>();
        var split = await db.AloneAsync(
            async () =>
            {
                await SeedAsync(roles).ConfigureAwait(false);
                await geo.SeedAsync(ct).ConfigureAwait(false);
                await outbounds.SeedAsync(ct).ConfigureAwait(false);
                await templates.SeedAsync(ct).ConfigureAwait(false);
                var routes = new RouteStore(db);
                if (!existed)
                {
                    await routes.AddDefaultsAsync(ct).ConfigureAwait(false);
                }
                await routes.SeedLocalAsync(ct).ConfigureAwait(false);

                return await configs.SplitPathsAsync(ct).ConfigureAwait(false);
            },
            ct).ConfigureAwait(false);
        await scope.ServiceProvider.GetRequiredService<TransportProxyStore>().MigrateLegacyAsync(ct).ConfigureAwait(false);
        var logger = loggers.CreateLogger(typeof(ServerDatabase).FullName!);
        foreach (var moved in split)
        {
            logger.LogWarning(
                "the websocket of {Endpoint} shared its path with {Keeper} on TCP port {Port}, and the front let neither in; it comes under a path of its own now",
                moved.Name,
                moved.Keeper,
                moved.Port);
        }

        foreach (var move in moves)
        {
            Tell(logger, move);
        }
    }

    // Names in the log what became of a rule whose client addresses went over to the clients.
    private static void Tell(ILogger logger, RuleSourcesMove move)
    {
        var sources = string.Join(", ", move.Sources);
        if (move.IsTooMany)
        {
            logger.LogWarning(
                "the rule '{Rule}' matched the client addresses {Sources}, which rules take no more; {Standing} clients stand there, more than one rule names, and the rule is turned off",
                move.Rule,
                sources,
                move.Standing);
        }
        else if (move.Added.Count > 0)
        {
            logger.LogWarning(
                "the rule '{Rule}' matched the client addresses {Sources}, which rules take no more; it names the clients standing there instead: {Clients}",
                move.Rule,
                sources,
                string.Join(", ", move.Added));
        }
        else if (move.Clients.Count > 0)
        {
            logger.LogWarning(
                "the rule '{Rule}' matched the client addresses {Sources}, which rules take no more; no client of the panel stands there, and the rule keeps the clients it names",
                move.Rule,
                sources);
        }
        else if (move.WasEnabled)
        {
            logger.LogWarning(
                "the rule '{Rule}' matched the client addresses {Sources}, which rules take no more; no client of the panel stands there, and the rule is turned off rather than taking every client",
                move.Rule,
                sources);
        }
        else
        {
            logger.LogWarning(
                "the rule '{Rule}' matched the client addresses {Sources}, which rules take no more; no client of the panel stands there, and the rule stays off, as on it would take every client",
                move.Rule,
                sources);
        }
    }

    /// <summary>
    /// Creates the built in role and keeps its claims level with the rights the server knows.
    /// </summary>
    public static async Task SeedAsync(RoleManager<AppRole> roles)
    {
        var role = await roles.FindByNameAsync(Roles.Admin).ConfigureAwait(false);
        if (role is null)
        {
            role = new AppRole(Roles.Admin)
            {
                Title = Roles.AdminTitle,
                IsBuiltin = true,
                CreatedUtc = DateTimeOffset.UtcNow,
            };

            await roles.CreateAsync(role).ConfigureAwait(false);
        }
        else if (!role.IsBuiltin)
        {
            role.IsBuiltin = true;
            await roles.UpdateAsync(role).ConfigureAwait(false);
        }

        var held = (await roles.GetClaimsAsync(role).ConfigureAwait(false))
            .Where(claim => claim.Type == Scopes.ClaimType)
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var scope in Scopes.All.Where(scope => !held.Contains(scope)))
        {
            await roles.AddClaimAsync(role, new Claim(Scopes.ClaimType, scope)).ConfigureAwait(false);
        }
    }
}
