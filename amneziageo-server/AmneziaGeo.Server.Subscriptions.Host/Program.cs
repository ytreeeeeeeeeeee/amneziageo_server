using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Subscriptions;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
});
var options = builder.Configuration.GetSection("Subscriptions");
var directory = options["Directory"] ?? "/var/lib/amneziageo-subscriptions";
var publications = new SubscriptionPublications(directory);
try
{
    await publications.CheckOwnerAsync(CancellationToken.None).ConfigureAwait(false);
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine(ex);
    return 2;
}


if (args is ["publish", var file])
{
    return await PublishAsync(publications, file).ConfigureAwait(false);
}

if (args.Length != 0 && args[0] != "federation")
{
    Console.Error.WriteLine("Usage: AmneziaGeo.Server.Subscriptions.Host [publish <file> | federation ...]");
    return 2;
}

var configured = options.Get<SubscriptionSettings>() ?? SubscriptionDefaults.Settings;
var settings = configured with
{
    Separate = true,
    Listen = configured.Listen.Count == 0 ? ["127.0.0.1"] : configured.Listen,
};
if (args.Length > 0)
{
    builder.AddStandaloneFederation(directory, "subscriptions", settings, publications);
    var commands = builder.Build();
    await using (commands.ConfigureAwait(false))
    {
        return await StandaloneFederationCommands.RunAsync(commands, args, CancellationToken.None).ConfigureAwait(false);
    }
}

if (settings.Certificate.Length == 0 || settings.CertificateKey.Length == 0)
{
    Console.Error.WriteLine("Set Subscriptions__Certificate and Subscriptions__CertificateKey to PEM files.");
    return 2;
}

if (settings.Domains.Any(string.IsNullOrWhiteSpace))
{
    Console.Error.WriteLine("The subscription domains must not be empty.");
    return 2;
}

if (SubscriptionRules.Check(settings, new PanelSettings { Port = 0 }) is { } fault)
{
    Console.Error.WriteLine(fault.Message);
    return 2;
}

var material = new CertificateMaterial(File.ReadAllText(settings.Certificate), File.ReadAllText(settings.CertificateKey));
using var certificate = material.Load(DateTimeOffset.UtcNow);
var certificates = new X509Certificate2Collection();
certificates.ImportFromPem(material.Chain);
var chain = new X509Certificate2Collection(certificates.OfType<X509Certificate2>().Where(item => !item.Equals(certificate)).ToArray());

builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
builder.Services.AddSingleton<ISubscriptionSource>(publications);
builder.Services.AddSingleton<SubscriptionChanges>();
builder.AddStandaloneFederation(directory, "subscriptions", settings, publications);
builder.Services.AddSingleton<DeviceHolds>();
builder.Services.AddSingleton(services => SubscriptionPage.Of(services.GetRequiredService<IWebHostEnvironment>()));
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 4096;
    foreach (var address in ListenAddresses(settings.Listen))
    {
        kestrel.Listen(address, settings.Port, listener => listener.UseHttps(https =>
        {
            https.ServerCertificate = certificate;
            https.ServerCertificateChain = chain;
        }));
    }
});

var app = builder.Build();
await app.PrepareStandaloneFederationAsync(CancellationToken.None).ConfigureAwait(false);
app.MapStandaloneFederation();
var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
var changes = app.Services.GetRequiredService<SubscriptionChanges>();
using var watch = publications.WatchChanges(changes, app.Logger);
app.MapFallback("{**path}", context =>
{
    if (context.Request.Path == "/health" && HttpMethods.IsGet(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }

    if (!settings.IsEnabled)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    return SubscriptionAnswer.WriteAsync(context, settings, scopes);
});

try
{
    await app.RunAsync().ConfigureAwait(false);
    return 0;
}
finally
{
    foreach (var item in certificates)
    {
        item.Dispose();
    }
}

static IEnumerable<IPAddress> ListenAddresses(IReadOnlyList<string> entries)
{
    var addresses = entries.Select(IPAddress.Parse).Distinct().ToArray();
    if (addresses.Contains(IPAddress.IPv6Any))
    {
        return [IPAddress.IPv6Any];
    }

    return addresses.Contains(IPAddress.Any)
        ? addresses.Where(address => address.Equals(IPAddress.Any) || address.AddressFamily == AddressFamily.InterNetworkV6)
        : addresses;
}

static async Task<int> PublishAsync(SubscriptionPublications publications, string file)
{
    try
    {
        using var input = File.OpenRead(file);
        var publication = await JsonSerializer.DeserializeAsync<SubscriptionPublication>(input, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .ConfigureAwait(false);
        if (publication is null)
        {
            Console.Error.WriteLine("The subscription publication is empty.");
            return 2;
        }

        var saved = await publications.PublishAsync(publication, CancellationToken.None).ConfigureAwait(false);
        Console.WriteLine(saved ? "Subscription published." : "Subscription is already published.");
        return 0;
    }
    catch (JsonException)
    {
        Console.Error.WriteLine("The subscription publication has invalid JSON.");
        return 2;
    }
    catch (InvalidDataException)
    {
        Console.Error.WriteLine("The subscription publication is invalid or conflicts with the current version.");
        return 2;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
    {
        Console.Error.WriteLine("Could not read or store the subscription publication.");
        return 1;
    }
}
