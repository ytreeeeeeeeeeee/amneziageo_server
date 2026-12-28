namespace AmneziaGeo.Server.Dal;

internal sealed class FederationIdentityEntity
{
    public int Id { get; set; }

    public Guid ServerId { get; set; }

    public byte[]? SigningKey { get; set; }
}

internal sealed class FederationInvitationEntity
{
    public byte[] TokenHash { get; set; } = [];

    public required string RoleScopeJson { get; set; }

    public DateTime ExpiresUtc { get; set; }

    public Guid? AcceptedPeerId { get; set; }
}

internal sealed class FederationRevocationEntity
{
    public required string LinkId { get; set; }

    public Guid PeerId { get; set; }

    public required byte[] PeerKey { get; set; }
}

internal sealed class FederationPeerEntity
{
    public bool Disabled { get; set; }

    public string? RemoteBlock { get; set; }

    public string? CheckResult { get; set; }

    public DateTime? CheckedUtc { get; set; }

    public Guid Id { get; set; }

    public required string HttpsAddress { get; set; }

    public required string RolesJson { get; set; }

    public DateTime PairedUtc { get; set; }

    public string? LinkId { get; set; }

    public byte[]? PeerKey { get; set; }

    public string? PolicyJson { get; set; }

    public long PolicyRevision { get; set; }

    public bool AutomaticRefresh { get; set; } = true;

    public long SendRevision { get; set; }

    public long ReceiveRevision { get; set; }

    public long ReplicaSendRevision { get; set; }

    public long ReplicaReceiveRevision { get; set; }

    public string? ServicesJson { get; set; }

    public string? ReceivedJson { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public DateTime? LastSuccessUtc { get; set; }

    public string? ExchangeError { get; set; }
}

internal sealed class FederationReplicaGrantEntity
{
    public Guid PeerId { get; set; }

    public required string LinkId { get; set; }

    public long ClientId { get; set; }

    public required byte[] SourceTokenHash { get; set; }

    public required byte[] TokenHash { get; set; }
}

internal sealed class FederationReplicaSelectionEntity
{
    public Guid Id { get; set; }

    public Guid PeerId { get; set; }

    public required string LinkId { get; set; }

    public required string Role { get; set; }

    public long AnchorClientId { get; set; }

    public required byte[] SourceTokenHash { get; set; }

    public required byte[] TokenHash { get; set; }
}

internal sealed class FederationReplicaEntity
{
    public Guid PeerId { get; set; }

    public required string LinkId { get; set; }

    public required byte[] TokenHash { get; set; }

    public required string Body { get; set; }

    public string Role { get; set; } = "subscriptions";

    public bool Extended { get; set; }

    public DateTime ReceivedUtc { get; set; }
}

internal sealed class FederationPublicReplicaEntity
{
    public Guid PeerId { get; set; }

    public required string LinkId { get; set; }

    public required byte[] TokenHash { get; set; }

    public required string Body { get; set; }

    public string? TransportProofs { get; set; }

    public required string Role { get; set; }

    public DateTime ReceivedUtc { get; set; }
}

internal sealed class FederationRecoveryTicketEntity
{
    public required byte[] CodeHash { get; set; }

    public required byte[] Challenge { get; set; }

    public Guid PeerId { get; set; }

    public required string LinkId { get; set; }

    public long PolicyRevision { get; set; }

    public required byte[] TokenHash { get; set; }

    public required string Role { get; set; }

    public long? MemberId { get; set; }

    public required byte[] Digest { get; set; }

    public DateTime ExpiresUtc { get; set; }
}
