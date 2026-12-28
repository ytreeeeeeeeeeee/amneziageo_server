using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Routing.Probe;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Routing.Template;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// The accounts, roles, sessions and audit trail of the server.
/// </summary>
public sealed class AppDbContext : IdentityDbContext<AppUser, AppRole, long>
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<IMigrationsSqlGenerator, OutboundMigrationsSqlGenerator>();

    /// <summary>
    /// ctor
    /// </summary>
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<SessionEntity> Sessions => Set<SessionEntity>();

    public DbSet<RefreshTokenEntity> RefreshTokens => Set<RefreshTokenEntity>();

    public DbSet<ApiTokenEntity> ApiTokens => Set<ApiTokenEntity>();

    public DbSet<AuditEntity> AuditEntries => Set<AuditEntity>();

    public DbSet<ConfigEntity> Configs => Set<ConfigEntity>();

    public DbSet<ConfigDraftEntity> ConfigDrafts => Set<ConfigDraftEntity>();

    public DbSet<ClientEntity> Clients => Set<ClientEntity>();

    public DbSet<TrafficEntity> Traffic => Set<TrafficEntity>();

    public DbSet<TrafficPeriodEntity> TrafficPeriods => Set<TrafficPeriodEntity>();

    public DbSet<GeoSourceEntity> GeoSources => Set<GeoSourceEntity>();

    public DbSet<OutboundEntity> Outbounds => Set<OutboundEntity>();

    public DbSet<RoutingEntryEntity> Rules => Set<RoutingEntryEntity>();

    public DbSet<TrafficRuleEntity> TrafficRules => Set<TrafficRuleEntity>();

    public DbSet<RoutingEntryRuleEntity> RoutingEntryRules => Set<RoutingEntryRuleEntity>();

    public DbSet<BalancerEntity> Balancers => Set<BalancerEntity>();

    public DbSet<DnsSettingsEntity> Resolver => Set<DnsSettingsEntity>();

    public DbSet<DnsStandingEntity> Standings => Set<DnsStandingEntity>();

    public DbSet<StandInEntity> StandIns => Set<StandInEntity>();

    public DbSet<TermsEntity> Terms => Set<TermsEntity>();

    public DbSet<AccessEntity> Access => Set<AccessEntity>();

    public DbSet<PanelEntity> Panel => Set<PanelEntity>();

    public DbSet<TemplateEntity> Templates => Set<TemplateEntity>();

    public DbSet<DefaultTemplateEntity> DefaultTemplates => Set<DefaultTemplateEntity>();

    public DbSet<RoutingPresetEntity> RoutingPresets => Set<RoutingPresetEntity>();

    public DbSet<SubscriptionEntity> Subscription => Set<SubscriptionEntity>();

    public DbSet<ClientUpdateEntity> ClientUpdates => Set<ClientUpdateEntity>();

    public DbSet<SeedEntity> Seeds => Set<SeedEntity>();

    public DbSet<TransportProxyEntity> TransportProxies => Set<TransportProxyEntity>();

    public DbSet<ProxySourceEntity> ProxySources => Set<ProxySourceEntity>();

    /// <summary>
    /// Shapes the tables the server adds to the identity ones.
    /// </summary>
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(entity =>
        {
            entity.Property(user => user.DisplayName).HasMaxLength(128);
            entity.Property(user => user.HostUserName).HasMaxLength(64);
            entity.HasIndex(user => user.HostUserName).IsUnique();
        });

        builder.Entity<AppRole>(entity => entity.Property(role => role.Title).HasMaxLength(128));

        builder.Entity<SessionEntity>(entity =>
        {
            entity.HasOne(session => session.User)
                .WithMany()
                .HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Property(session => session.Scheme).HasConversion<string>().HasMaxLength(32);
            entity.HasIndex(session => new { session.UserId, session.EndedUtc });
        });

        builder.Entity<RefreshTokenEntity>(entity =>
        {
            entity.HasOne(token => token.Session)
                .WithMany()
                .HasForeignKey(token => token.SessionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(token => token.TokenHash).IsUnique();
        });

        builder.Entity<ApiTokenEntity>(entity =>
        {
            entity.Property(token => token.Name).HasMaxLength(ApiTokenRules.MaxNameLength);
            entity.Property(token => token.Role).HasMaxLength(256);
            entity.Property(token => token.LastAddress).HasMaxLength(64);
            entity.HasIndex(token => token.Name).IsUnique();
            entity.HasIndex(token => token.TokenHash).IsUnique();
            entity.HasIndex(token => token.Role);
        });

        builder.Entity<AuditEntity>(entity =>
        {
            entity.Property(entry => entry.Scheme).HasConversion<string>().HasMaxLength(32);
            entity.Property(entry => entry.Action).HasMaxLength(64);
            entity.HasIndex(entry => entry.AtUtc);
        });

        builder.Entity<ConfigEntity>(entity =>
        {
            entity.Property(config => config.Name).HasMaxLength(ConfigRules.MaxNameLength);
            entity.Property(config => config.Host).HasMaxLength(ConfigRules.MaxHostLength);
            entity.Property(config => config.Ipv6AutoAddress).HasDefaultValue(string.Empty);
            entity.Property(config => config.WebSocketPath).HasMaxLength(ConfigRules.MaxWebSocketPathLength);
            entity.HasIndex(config => config.Name).IsUnique();
        });

        builder.Entity<ConfigDraftEntity>(entity =>
        {
            entity.HasKey(one => one.ConfigId);
            entity.HasOne<ConfigEntity>().WithOne().HasForeignKey<ConfigDraftEntity>(one => one.ConfigId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ClientEntity>(entity =>
        {
            entity.Property(one => one.TrafficResetRx).HasConversion<string>();
            entity.Property(one => one.TrafficResetTx).HasConversion<string>();
            entity.Property(client => client.Name).HasMaxLength(ClientRules.MaxNameLength);
            entity.Property(client => client.Note).HasMaxLength(ClientRules.MaxNoteLength);
            entity.Property(client => client.SubscriptionId).HasMaxLength(ClientRules.MaxSubscriptionLength);
            entity.Property(client => client.Disconnect).HasDefaultValue(true);
            entity.Property(client => client.OverrideLimits).HasDefaultValue(false);
            entity.HasIndex(client => new { client.ConfigId, client.Name }).IsUnique();
            entity.HasIndex(client => client.PublicKey).IsUnique();
            entity.HasOne<ConfigEntity>()
                .WithMany()
                .HasForeignKey(client => client.ConfigId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(client => client.TemplateId);
            entity.HasIndex(client => client.SubscriptionId);
        });

        builder.Entity<TrafficEntity>(entity =>
        {
            entity.HasIndex(row => new { row.ClientId, row.Day }).IsUnique();
            entity.HasOne<ClientEntity>()
                .WithMany()
                .HasForeignKey(row => row.ClientId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TrafficPeriodEntity>(entity =>
        {
            entity.HasKey(row => new { row.ClientId, row.Period });
            entity.Property(row => row.Period).HasMaxLength(5);
            entity.Property(row => row.Generation).HasMaxLength(128);
            entity.HasOne<ClientEntity>()
                .WithMany()
                .HasForeignKey(row => row.ClientId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TemplateEntity>(entity =>
        {
            entity.Property(template => template.Name).HasMaxLength(TemplateRules.MaxNameLength);
            entity.HasIndex(template => template.Name).IsUnique();
        });

        builder.Entity<RoutingPresetEntity>(entity =>
        {
            entity.Property(record => record.DefaultKey).HasMaxLength(32);
            entity.HasIndex(record => record.DefaultKey).IsUnique();
            entity.Property(preset => preset.Name).HasMaxLength(PresetRules.MaxNameLength);
            entity.Property(preset => preset.Uid).HasMaxLength(PresetRules.UidLength);
            entity.HasIndex(preset => preset.Name).IsUnique();
            entity.HasIndex(preset => preset.Uid).IsUnique();
        });

        builder.Entity<GeoSourceEntity>(entity =>
        {
            entity.Property(source => source.Name).HasMaxLength(GeoSourceRules.MaxNameLength);
            entity.Property(source => source.DefaultKey).HasMaxLength(GeoSourceRules.MaxNameLength);
            entity.Property(source => source.Kind).HasMaxLength(16);
            entity.Property(source => source.Url).HasMaxLength(GeoSourceRules.MaxUrlLength);
            entity.HasIndex(source => source.Name).IsUnique();
            entity.HasIndex(source => source.Position);
        });

        builder.Entity<OutboundEntity>(entity =>
        {
            entity.UseTptMappingStrategy();
            entity.HasIndex(outbound => outbound.ParentId);
            entity.Property(outbound => outbound.Id).UseAutoincrement();
            entity.Property(outbound => outbound.Name).HasMaxLength(OutboundRules.MaxNameLength);
            entity.Property(outbound => outbound.Kind).HasMaxLength(16);
            entity.Property(outbound => outbound.Probe).HasMaxLength(ProbeDefaults.MaxAddressLength);
            entity.HasIndex(outbound => outbound.Name).IsUnique();
            entity.HasIndex(outbound => outbound.Mark).IsUnique();
            entity.HasIndex(outbound => outbound.Position);
        });

        builder.Entity<LocalOutboundEntity>().ToTable("LocalOutbounds");

        builder.Entity<InterfaceOutboundEntity>(entity =>
        {
            entity.ToTable("InterfaceOutbounds");
            entity.Property(outbound => outbound.InterfaceName).HasMaxLength(OutboundRules.MaxNameLength);
            entity.Property(outbound => outbound.Gateway4).HasMaxLength(64);
            entity.Property(outbound => outbound.Gateway6).HasMaxLength(64);
        });

        builder.Entity<AwgOutboundEntity>(entity =>
        {
            entity.ToTable("AwgOutbounds");
            entity.Property(outbound => outbound.Host).HasMaxLength(ConfigRules.MaxHostLength);
        });

        builder.Entity<DnsSettingsEntity>(entity =>
        {
            entity.Property(row => row.Listen).HasMaxLength(512);
            entity.Property(row => row.FilesDns).HasMaxLength(512);
        });

        builder.Entity<DnsStandingEntity>(entity =>
        {
            entity.Property(row => row.Address).HasMaxLength(64);
            entity.HasIndex(row => new { row.RuleId, row.Address }).IsUnique();
        });

        builder.Entity<StandInEntity>(entity =>
        {
            entity.Property(row => row.Name).HasMaxLength(255);
            entity.Property(row => row.Address).HasMaxLength(64);
            entity.Property(row => row.Real).HasMaxLength(64);
            entity.Property(row => row.Scope).HasMaxLength(2048).HasDefaultValue(string.Empty);
            entity.HasIndex(row => new { row.Name, row.Scope }).IsUnique();
        });

        builder.Entity<TermsEntity>(entity =>
        {
            entity.Property(row => row.Login).HasMaxLength(256);
        });

        builder.Entity<CertificateCatalogEntity>(entity =>
        {
            entity.ToTable("CertificateCatalog");
            entity.Property(row => row.Name).HasMaxLength(CertificateCatalogStore.NameLength);
            entity.Property(row => row.ChainPath).HasMaxLength(CertificateCatalogStore.PathLength);
            entity.Property(row => row.KeyPath).HasMaxLength(CertificateCatalogStore.PathLength);
        });

        builder.Entity<CertificateBindingEntity>(entity =>
        {
            entity.ToTable("CertificateBindings");
            entity.HasKey(row => new { row.Transport, row.Address, row.Port, row.ServerName });
            entity.Property(row => row.Transport).HasConversion<string>().HasMaxLength(8);
            entity.Property(row => row.Address).HasMaxLength(64);
            entity.Property(row => row.ServerName).HasMaxLength(253);
            entity.HasOne<CertificateCatalogEntity>().WithMany().HasForeignKey(row => row.CertificateId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PanelEntity>(entity =>
        {
            entity.Property(row => row.Listen).HasMaxLength(1024);
            entity.Property(row => row.Domains).HasMaxLength(4096);
            entity.Property(row => row.Path).HasMaxLength(PanelRules.MaxPathLength);
            entity.Property(row => row.Certificate).HasMaxLength(PanelRules.MaxFileLength);
            entity.Property(row => row.CertificateKey).HasMaxLength(PanelRules.MaxFileLength);
            entity.Property(row => row.Language).HasMaxLength(8);
            entity.Property(row => row.NameTemplate).HasMaxLength(ConfigName.MaxLength);
            entity.Property(row => row.ProxyNameTemplate).HasMaxLength(ProxyName.MaxLength).HasDefaultValue(ProxyName.Default);
        });

        builder.Entity<SubscriptionEntity>(entity =>
        {
            entity.Property(row => row.Listen).HasMaxLength(1024);
            entity.Property(row => row.Domains).HasMaxLength(4096);
            entity.Property(row => row.Path).HasMaxLength(PanelRules.MaxPathLength);
            entity.Property(row => row.Certificate).HasMaxLength(PanelRules.MaxFileLength);
            entity.Property(row => row.CertificateKey).HasMaxLength(PanelRules.MaxFileLength);
            entity.Property(row => row.Title).HasMaxLength(SubscriptionRules.MaxTitleLength);
        });

        builder.Entity<ClientUpdateEntity>(entity =>
        {
            entity.Property(row => row.Source).HasMaxLength(16);
            entity.Property(row => row.Address).HasMaxLength(ClientUpdateRules.MaxAddressLength);
            entity.Property(row => row.AdditionalSourcesJson).HasDefaultValue("[]");
            entity.Property(row => row.Token).HasMaxLength(ClientUpdateRules.MaxTokenLength);
            entity.Property(row => row.Directory).HasMaxLength(PanelRules.MaxFileLength);
            entity.Property(row => row.Path).HasMaxLength(PanelRules.MaxPathLength);
        });

        builder.Entity<BalancerEntity>(entity =>
        {
            entity.Property(balancer => balancer.Name).HasMaxLength(BalanceRules.MaxNameLength);
            entity.Property(balancer => balancer.Strategy).HasMaxLength(16);
            entity.Property(balancer => balancer.Dns).HasDefaultValue(string.Empty);
            entity.HasIndex(balancer => balancer.Name).IsUnique();
            entity.HasIndex(balancer => balancer.Position);
        });

        builder.Entity<RoutingEntryEntity>(entity =>
        {
            entity.ToTable("RoutingEntries");
            entity.Property(row => row.Name).HasMaxLength(RouteRules.MaxNameLength);
            entity.Property(row => row.Action).HasMaxLength(16);
            entity.Property(row => row.Protocol).HasMaxLength(16);
            entity.Property(row => row.Outbound).HasMaxLength(ConfigRules.MaxNameLength);
            entity.HasIndex(row => row.Position);
            entity.HasMany(row => row.Matches).WithOne().HasForeignKey(match => match.EntryId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<RoutingEntryRuleEntity>(entity =>
        {
            entity.HasKey(match => new { match.EntryId, match.RuleId });
            entity.HasOne(match => match.Rule).WithMany().HasForeignKey(match => match.RuleId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(match => new { match.EntryId, match.Position }).IsUnique();
        });

        builder.Entity<TrafficRuleEntity>(entity =>
        {
            entity.Property(rule => rule.Name).HasMaxLength(RouteRules.MaxNameLength);
            entity.Property(rule => rule.DefaultKey).HasMaxLength(32);
            entity.Property(rule => rule.DnsMode).HasMaxLength(16).HasDefaultValue("custom");
            entity.HasIndex(rule => rule.Name).IsUnique();
            entity.HasIndex(rule => rule.DefaultKey).IsUnique();
        });

        builder.Entity<TransportProxyEntity>(entity =>
        {
            entity.Property(proxy => proxy.Name).HasMaxLength(64).UseCollation("NOCASE");
            entity.Property(proxy => proxy.Transport).HasMaxLength(16);
            entity.Property(proxy => proxy.Hosted).HasDefaultValue(true);
            entity.Property(proxy => proxy.HttpMethod).HasMaxLength(4).HasDefaultValue("GET");
            entity.Property(proxy => proxy.Host).HasMaxLength(253);
            entity.Property(proxy => proxy.Path).HasMaxLength(64);
            entity.Property(proxy => proxy.TargetsJson).HasDefaultValue(string.Empty);
            entity.Property(proxy => proxy.TokensJson).HasDefaultValue(string.Empty);
            entity.Property(proxy => proxy.AllowAnonymous).HasDefaultValue(false);
            entity.Property(proxy => proxy.AccessVersion).HasDefaultValue(0L);
            entity.HasIndex(proxy => new { proxy.Name, proxy.Transport }).IsUnique();
            entity.HasIndex(proxy => proxy.LegacyConfigId).IsUnique();
        });

        builder.Entity<FederationIdentityEntity>(entity =>
        {
            entity.ToTable("FederationIdentity");
            entity.Property(identity => identity.Id).ValueGeneratedNever();
        });

        builder.Entity<FederationInvitationEntity>(entity =>
        {
            entity.ToTable("FederationInvitations");
            entity.HasKey(invite => invite.TokenHash);
            entity.HasIndex(invite => invite.ExpiresUtc);
            entity.HasIndex(invite => invite.AcceptedPeerId);
        });

        builder.Entity<FederationRevocationEntity>(entity =>
        {
            entity.ToTable("FederationRevocations");
            entity.HasKey(row => new { row.PeerId, row.LinkId });
        });

        builder.Entity<FederationPeerEntity>(entity =>
        {
            entity.ToTable("FederationPeers");
            entity.Property(peer => peer.Id).ValueGeneratedNever();
            entity.Property(peer => peer.PolicyRevision).HasDefaultValue(0L);
            entity.Property(peer => peer.AutomaticRefresh).HasDefaultValue(true);
        });

        builder.Entity<FederationReplicaGrantEntity>(entity =>
        {
            entity.ToTable("FederationReplicaGrants");
            entity.HasKey(row => new { row.PeerId, row.ClientId });
            entity.HasOne<FederationPeerEntity>().WithMany().HasForeignKey(row => row.PeerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ClientEntity>().WithMany().HasForeignKey(row => row.ClientId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(row => row.TokenHash).IsUnique();
        });

        builder.Entity<FederationReplicaSelectionEntity>(entity =>
        {
            entity.ToTable("FederationReplicaSelections");
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.HasOne<FederationPeerEntity>().WithMany().HasForeignKey(row => row.PeerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ClientEntity>().WithMany().HasForeignKey(row => row.AnchorClientId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(row => new { row.PeerId, row.Role, row.AnchorClientId }).IsUnique();
            entity.HasIndex(row => row.TokenHash).IsUnique();
        });

        builder.Entity<FederationPublicReplicaEntity>(entity =>
        {
            entity.ToTable("FederationPublicReplicas");
            entity.HasKey(row => new { row.PeerId, row.TokenHash });
            entity.HasOne<FederationPeerEntity>().WithMany().HasForeignKey(row => row.PeerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(row => row.TokenHash);
            entity.HasIndex(row => row.ReceivedUtc);
        });

        builder.Entity<FederationRecoveryTicketEntity>(entity =>
        {
            entity.ToTable("FederationRecoveryTickets");
            entity.HasKey(row => row.CodeHash);
            entity.HasOne<FederationPeerEntity>().WithMany().HasForeignKey(row => row.PeerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(row => row.PeerId);
            entity.HasIndex(row => row.ExpiresUtc);
        });

        builder.Entity<FederationReplicaEntity>(entity =>
        {
            entity.ToTable("FederationReplicas");
            entity.Property(row => row.Role).HasDefaultValue("subscriptions");
            entity.Property(row => row.Extended).HasDefaultValue(false);
            entity.HasKey(row => new { row.PeerId, row.TokenHash });
            entity.HasOne<FederationPeerEntity>().WithMany().HasForeignKey(row => row.PeerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(row => row.TokenHash);
            entity.HasIndex(row => row.ReceivedUtc);
        });

        builder.Entity<SeedEntity>(entity =>
        {
            entity.HasKey(seed => seed.Name);
            entity.Property(seed => seed.Name).HasMaxLength(32);
        });
    }
}
