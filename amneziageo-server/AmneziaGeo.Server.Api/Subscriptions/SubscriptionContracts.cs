using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Core.Panel;

namespace AmneziaGeo.Server.Api.Subscriptions;

/// <summary>
/// The settings of the subscriptions as the panel reads them.
/// </summary>
public sealed record SubscriptionResponse(
    bool IsEnabled,
    bool Separate,
    IReadOnlyList<string> Listen,
    IReadOnlyList<string> Domains,
    int Port,
    bool Opened,
    string Path,
    string Certificate,
    string CertificateKey,
    int UpdateHours,
    string Title,
    IReadOnlyList<string> Certificates,
    IReadOnlyList<string> Addresses,
    string CertificateRoot,
    string Fault,
    int LinkedRefreshMinutes = SubscriptionSettings.DefaultLinkedRefreshMinutes);

/// <summary>
/// The settings the subscriptions are changed with; keep leaves the port the panel held open before it moved open in
/// the firewall of the host, as a rule of the host, instead of closing it.
/// </summary>
public sealed record SubscriptionRequest(
    bool IsEnabled,
    bool Separate,
    IReadOnlyList<string>? Listen,
    IReadOnlyList<string>? Domains,
    int Port,
    bool? Opened,
    string? Path,
    string? Certificate,
    string? CertificateKey,
    int UpdateHours,
    string? Title,
    bool? Keep = null,
    int? LinkedRefreshMinutes = null);

/// <summary>
/// What the page of a subscription shows: its title, its name, how often a client reads it again, the traffic its
/// clients made today against their daily limits added up, and its configurations.
/// </summary>
public sealed record SubscriptionView(
    string Title,
    string Name,
    int Hours,
    ulong Upload,
    ulong Download,
    ulong Total,
    IReadOnlyList<ClientSheet> Configs);

/// <summary>
/// Turns the settings of the subscriptions into what the panel reads and back.
/// </summary>
public static class SubscriptionAnswers
{
    /// <summary>
    /// Returns the settings with what the host offers to pick from and why the host refused them.
    /// </summary>
    public static SubscriptionResponse Settings(SubscriptionSettings settings, string fault, WebOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(fault);
        ArgumentNullException.ThrowIfNull(options);

        return new SubscriptionResponse(
            settings.IsEnabled,
            settings.Separate,
            settings.Listen,
            settings.Domains,
            settings.Port,
            settings.Opened,
            settings.Prefix,
            settings.Certificate,
            settings.CertificateKey,
            settings.UpdateHours,
            settings.Title,
            PanelChoices.Domains(options.CertificateRoot),
            PanelChoices.Addresses(),
            options.CertificateRoot,
            fault,
            settings.LinkedRefreshMinutes);
    }

    /// <summary>
    /// Returns what a request asks the subscriptions to become; a request without opened keeps the one held.
    /// </summary>
    public static SubscriptionSettings Draft(SubscriptionRequest request, SubscriptionSettings? held = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new SubscriptionSettings
        {
            IsEnabled = request.IsEnabled,
            Separate = request.Separate,
            Listen = PanelList.Of(request.Listen),
            Domains = PanelList.Of(request.Domains),
            Port = request.Port,
            Opened = request.Opened ?? held?.Opened ?? false,
            Path = Trim(request.Path).Trim('/'),
            Certificate = Trim(request.Certificate),
            CertificateKey = Trim(request.CertificateKey),
            UpdateHours = request.UpdateHours,
            LinkedRefreshMinutes = request.LinkedRefreshMinutes ?? held?.LinkedRefreshMinutes ?? SubscriptionSettings.DefaultLinkedRefreshMinutes,
            Title = Trim(request.Title),
        };
    }

    private static string Trim(string? value) => value is null ? string.Empty : value.Trim();
}
