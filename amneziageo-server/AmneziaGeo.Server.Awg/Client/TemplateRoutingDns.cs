namespace AmneziaGeo.Server.Awg.Client;

public sealed record TemplateDnsChoice(string Mode, long? OutboundId = null, IReadOnlyList<string>? Servers = null);

public sealed record TemplateRoutingDns(
    TemplateDnsChoice? Default = null,
    IReadOnlyDictionary<string, TemplateDnsChoice>? Overrides = null);
