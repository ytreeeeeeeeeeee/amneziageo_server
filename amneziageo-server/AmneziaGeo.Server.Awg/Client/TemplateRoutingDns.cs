namespace AmneziaGeo.Server.Awg.Client;

public sealed record TemplateDnsChoice(string Mode, long? OutboundId = null, IReadOnlyList<string>? Servers = null);

public sealed record TemplateRoutingDns(
    TemplateDnsChoice? Default = null,
    IReadOnlyDictionary<string, TemplateDnsChoice>? Overrides = null);

/// <summary>
/// Keeps the last answers per DNS source, domain and record type.
/// </summary>
public sealed record TemplateDnsSnapshot(
    IReadOnlyDictionary<string, string[]> Answers,
    IReadOnlyList<string> LegacyRanges,
    bool Retry);
