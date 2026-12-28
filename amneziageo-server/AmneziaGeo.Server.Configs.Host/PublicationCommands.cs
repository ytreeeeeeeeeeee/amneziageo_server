using System.Text.Json;
using AmneziaGeo.Server.Subscriptions;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Configs.Host;

/// <summary>
/// Manages local configuration publications.
/// </summary>
internal static class PublicationCommands
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Runs a local publication command.
    /// </summary>
    public static async Task<int> RunAsync(SubscriptionPublications publications, string[] args)
    {
        try
        {
            switch (args)
            {
                case ["publish", var file]:
                    await PublishAsync(publications, file).ConfigureAwait(false);
                    return 0;
                case ["export", var idFile, var outputFile]:
                    await ExportAsync(publications, idFile, outputFile).ConfigureAwait(false);
                    return 0;
                default:
                    Console.Error.WriteLine("Usage: AmneziaGeo.Server.Configs.Host [publish <file> | export <id-file> <output-file> | federation ...]");
                    return 2;
            }
        }
        catch (JsonException)
        {
            Console.Error.WriteLine("The configuration publication has invalid JSON.");
            return 2;
        }
        catch (InvalidDataException)
        {
            Console.Error.WriteLine("The configuration publication is missing, invalid or conflicts with the current version.");
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Console.Error.WriteLine("Could not read, store or export the configuration publication.");
            return 1;
        }
    }

    private static async Task PublishAsync(SubscriptionPublications publications, string file)
    {
        using var input = File.OpenRead(file);
        var publication = await JsonSerializer.DeserializeAsync<SubscriptionPublication>(input, Web).ConfigureAwait(false)
            ?? throw new InvalidDataException("A publication is required.");
        var saved = await publications.PublishAsync(publication, CancellationToken.None).ConfigureAwait(false);
        Console.WriteLine(saved ? "Configuration publication saved." : "Configuration publication is already saved.");
    }

    private static async Task ExportAsync(SubscriptionPublications publications, string idFile, string outputFile)
    {
        var id = (await File.ReadAllTextAsync(idFile).ConfigureAwait(false)).Trim();
        var publication = await publications.ReadPublicationAsync(id, CancellationToken.None).ConfigureAwait(false)
            ?? throw new InvalidDataException("There is no publication for this ID.");
        var destination = Path.GetFullPath(outputFile);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".publication-{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temporary, options);
        try
        {
            using (output)
            {
                await JsonSerializer.SerializeAsync(output, publication, Web).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination);
            Console.WriteLine("Configuration publication exported.");
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
