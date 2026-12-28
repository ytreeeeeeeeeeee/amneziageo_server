using AmneziaGeo.Server.Core.Diagnostics;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Api.Diagnostics;

/// <summary>
/// Wires the journal of the panel into the logging and the container.
/// </summary>
public static class DiagnosticsServices
{
    /// <summary>
    /// Registers the journal of the panel as a log provider, its file beside the database and the service that fills it.
    /// </summary>
    public static WebApplicationBuilder AddJournal(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var database = builder.Configuration["Database:Path"] is { Length: > 0 } set ? set : ServerDatabase.DefaultPath();
        var journal = new PanelJournal(JournalDefaults.View, TimeProvider.System);
        var records = new JournalRecords(JournalRecords.PathNear(database));
        journal.MinimumLevel = PanelJournal.Level(builder.Configuration["Logging:LogLevel:Default"]) ?? LogLevel.Information;
        try
        {
            journal.MinimumLevel = PanelJournal.Level(records.ReadMinimumLevel()) ?? journal.MinimumLevel;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            journal.CreateLogger(nameof(PanelJournal)).LogWarning(ex, "The journal minimum level could not be read");
        }

        builder.Logging.AddProvider(journal).AddFilter<PanelJournal>("AmneziaGeo.", LogLevel.Trace);
        builder.Services.AddSingleton(journal);
        builder.Services.AddSingleton(records);
        builder.Services.AddSingleton(JournalLimits.From(builder.Configuration));
        builder.Services.AddSingleton<JournalHost>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<JournalHost>());

        return builder;
    }
}
