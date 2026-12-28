using System.Text.Json;
using System.Text.Json.Serialization;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Remembers update directions while synchronization is paused.
/// </summary>
public sealed record FederationUpdatePause(bool Receive, bool Send, bool Removed);

public sealed record FederationRolePolicy(string Role, bool SendCatalog, bool ReceiveCatalog,
    bool ReceiveReplicas, bool ServeReplicas, bool Own = false, bool AllowRecovery = false, bool PublishToClients = false,
    bool? ReceiveEnabled = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FederationUpdatePause? UpdatePause { get; init; }
}

public sealed record FederationPeerPolicy(long Revision, bool AutomaticRefresh, FederationRolePolicy[] Roles)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public bool IsValidFor(string rolesJson) => IsValidFor(PairedRoles(rolesJson));

    private bool IsValidFor(PairedRole[] paired) =>
        Roles is { } requested && requested.Length == paired.Length
        && requested.All(role => role is not null && paired.Any(limit => Fits(role, limit)))
        && requested.Select(role => role.Role).Distinct(StringComparer.Ordinal).Count() == requested.Length;

    internal static string InitialJson(string rolesJson)
    {
        var policy = Read(rolesJson, null, 0);
        return JsonSerializer.Serialize(policy.Roles.Select(role => role with { PublishToClients = role.SendCatalog }), Json);
    }

    internal static FederationPeerPolicy Read(string rolesJson, string? policyJson, long revision)
    {
        var paired = PairedRoles(rolesJson);
        var automaticRefresh = paired.Any(role => role.Receive);
        if (policyJson is null)
        {
            return new FederationPeerPolicy(revision, automaticRefresh, [.. paired.Select(role =>
                new FederationRolePolicy(role.Role, role.Send, role.Receive, role.ReceiveReplicas, role.ReceiveReplicas))]);
        }

        var policy = new FederationPeerPolicy(revision, automaticRefresh,
            JsonSerializer.Deserialize<FederationRolePolicy[]>(policyJson, Json) ?? []);
        policy = policy with
        {
            Roles = [.. policy.Roles.Where(role => role.Role != "configs")
                .Select(role => role.Own ? role : role with { AllowRecovery = false })],
        };
        return policy.IsValidFor(paired) ? policy.ApplyDirections(paired) : new FederationPeerPolicy(revision, false, []);
    }

    public FederationPeerPolicy? ForDirections(string rolesJson)
    {
        var paired = PairedRoles(rolesJson);
        return IsValidFor(paired) ? ApplyDirections(paired) : null;
    }

    private FederationPeerPolicy ApplyDirections(PairedRole[] paired)
    {
        var roles = Roles.Select(role =>
        {
            var limit = paired.Single(item => item.Role == role.Role);
            var receive = limit.Receive && role.ReceiveEnabled != false;
            return role with
            {
                UpdatePause = role.Role == "updates" && !receive && !role.SendCatalog ? role.UpdatePause : null,
                ReceiveCatalog = receive,
                ReceiveReplicas = receive && limit.Profiles,
                ServeReplicas = receive && limit.Profiles,
                AllowRecovery = receive && role.AllowRecovery,
            };
        }).ToArray();
        return this with { AutomaticRefresh = roles.Any(role => role.ReceiveCatalog), Roles = roles };
    }

    internal FederationPeerPolicy WithoutDirections() => this with
    {
        AutomaticRefresh = false,
        Roles = [.. Roles.Select(role => role with
        {
            SendCatalog = false,
            ReceiveEnabled = false,
            ReceiveCatalog = false,
            ReceiveReplicas = false,
            ServeReplicas = false,
            AllowRecovery = false,
        })],
    };

    private sealed record PairedRole(string Role, bool Send, bool Receive, bool Profiles)
    {
        public bool ReceiveReplicas => Profiles && Receive;
    }

    private static bool Fits(FederationRolePolicy role, PairedRole limit) => role.Role == limit.Role
        && (limit.Send || !role.SendCatalog && !role.PublishToClients)
        && (role.ReceiveEnabled != true || limit.Receive)
        && (!role.ReceiveCatalog || limit.Receive)
        && (!role.Own || limit.Profiles)
        && (!role.ReceiveReplicas || limit.ReceiveReplicas)
        && (!role.ServeReplicas || role.ReceiveReplicas)
        && (!role.AllowRecovery || role.Own && limit.ReceiveReplicas
            && (role.ReceiveEnabled == true || role.ReceiveReplicas && role.ServeReplicas));

    private static PairedRole[] PairedRoles(string rolesJson)
    {
        using var document = JsonDocument.Parse(rolesJson);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var roles = new List<PairedRole>();
        foreach (var role in document.RootElement.EnumerateArray())
        {
            if (role.ValueKind != JsonValueKind.Object
                || !role.TryGetProperty("role", out var name) || name.ValueKind != JsonValueKind.String
                || name.GetString() is not { } kind || kind is not ("amnezia" or "updates" or "subscriptions" or "proxy")
                || !role.TryGetProperty("direction", out var direction) || direction.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var send = direction.GetString() is "send" or "both";
            var receive = direction.GetString() is "receive" or "both";
            roles.Add(new PairedRole(kind, send, receive, SupportsProfiles(role, kind)));
        }

        return [.. roles];
    }

    private static bool SupportsProfiles(JsonElement role, string kind) =>
        kind is "amnezia" or "subscriptions" && (role.TryGetProperty("profiles", out var profiles)
            ? profiles.ValueKind == JsonValueKind.True : kind == "subscriptions");

    public static bool SupportsProfiles(string rolesJson, string role) =>
        PairedRoles(rolesJson).Any(limit => limit.Role == role && limit.Profiles);
}
