using System.Text.Json;

namespace AmneziaGeo.Server.Api.Components;

internal sealed record ComponentStatus(bool Installed, string Kind, string State, bool Autostart)
{
    public static readonly ComponentStatus Missing = new(false, "none", "not installed", false);

    public bool Valid() => Installed
        ? (Kind is "package" or "docker" || Kind == "local" && !Autostart)
            && State is "running" or "stopped" or "unknown"
        : this == Missing;
}

internal sealed record ComponentCatalog(ComponentStatus Updates, ComponentStatus Subscriptions, ComponentStatus Configs)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public static readonly ComponentCatalog Empty = new(ComponentStatus.Missing, ComponentStatus.Missing, ComponentStatus.Missing);

    public ComponentStatus Amnezia { get; init; } = ComponentStatus.Missing;
    public ComponentStatus Proxy { get; init; } = ComponentStatus.Missing;

    public ComponentCatalog WithLocal(ComponentCatalog local) => new(
        PreferStandalone(Updates, local.Updates), PreferStandalone(Subscriptions, local.Subscriptions.Installed
            ? local.Subscriptions : PreferStandalone(Configs, ComponentStatus.Missing)),
        PreferStandalone(Configs, local.Configs))
    {
        Amnezia = local.Amnezia,
        Proxy = PreferStandalone(Proxy, local.Proxy),
    };

    private static ComponentStatus PreferStandalone(ComponentStatus standalone, ComponentStatus local) =>
        standalone.Installed && standalone.Kind != "local" ? standalone : local;

    public static bool Known(string role) => role is "updates" or "subscriptions" or "configs" or "proxy";

    public ComponentStatus Of(string role) => role switch
    {
        "updates" => Updates,
        "subscriptions" => Subscriptions,
        "configs" => Configs,
        "amnezia" => Amnezia,
        "proxy" => Proxy,
        _ => ComponentStatus.Missing,
    };

    public static ComponentCatalog Parse(string text)
    {
        var catalog = JsonSerializer.Deserialize<ComponentCatalog>(text, Json);
        if (catalog is null || !catalog.Updates.Valid() || !catalog.Subscriptions.Valid() || !catalog.Configs.Valid()
            || !catalog.Proxy.Valid() || !catalog.Amnezia.Valid())
        {
            throw new JsonException("Invalid component catalog");
        }

        return catalog;
    }
}
