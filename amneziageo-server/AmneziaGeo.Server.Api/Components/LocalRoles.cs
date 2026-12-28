using System.Text.Json;
using System.Text.Json.Serialization;

namespace AmneziaGeo.Server.Api.Components;

internal sealed record LocalRoles(bool Amnezia, bool Proxy, bool Subscriptions, bool Updates)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProxyPaused { get; init; }

    internal bool ProxyActive => Proxy && !ProxyPaused;

    private static readonly JsonSerializerOptions Json = new() { RespectRequiredConstructorParameters = true };

    internal static LocalRoles Read(string file, LocalRoles defaults) =>
        File.Exists(file)
            ? JsonSerializer.Deserialize<LocalRoles>(File.ReadAllText(file), Json)
                ?? throw new JsonException("Missing local roles")
            : defaults;

    internal void Write(string file)
    {
        var next = file + "." + Path.GetRandomFileName();
        try
        {
            File.WriteAllText(next, JsonSerializer.Serialize(this, Json));
            File.Move(next, file, overwrite: true);
        }
        finally
        {
            File.Delete(next);
        }
    }

    internal LocalRoles With(string role, bool installed) => role switch
    {
        "amnezia" => this with { Amnezia = installed },
        "proxy" => this with { Proxy = installed, ProxyPaused = false },
        "subscriptions" => this with { Subscriptions = installed },
        "updates" => this with { Updates = installed },
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    internal bool Allows(PathString path)
    {
        if (!Amnezia && (path.StartsWithSegments("/api/panel/awg") || path.StartsWithSegments("/api/configs")
            || path.StartsWithSegments("/api/panel/names") || path.StartsWithSegments("/api/geo")
            || path.StartsWithSegments("/api/templates") || path.StartsWithSegments("/api/balancers")
            || path.StartsWithSegments("/api/clients") || path.StartsWithSegments("/api/routing")
            || path.StartsWithSegments("/api/routing-entries") || path.StartsWithSegments("/api/traffic-rules")
            || path.StartsWithSegments("/api/outbounds") || path.StartsWithSegments("/api/dns")))
        {
            return false;
        }

        return (Proxy || (!path.StartsWithSegments("/api/proxies") && !path.StartsWithSegments("/api/panel/proxy-names")))
            && (Subscriptions || !path.StartsWithSegments("/api/subscription"))
            && (Updates || !path.StartsWithSegments("/api/client-updates"));
    }
}
