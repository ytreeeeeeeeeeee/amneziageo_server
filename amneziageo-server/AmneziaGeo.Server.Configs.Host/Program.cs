using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Configs.Host;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Subscriptions;

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
});
var options = builder.Configuration.GetSection("Configs");
var directory = options["Directory"] ?? "/var/lib/amneziageo-configs";
var publications = SubscriptionPublications.ForConfigs(directory);
try
{
    await publications.CheckOwnerAsync(CancellationToken.None).ConfigureAwait(false);
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine(ex);
    return 2;
}

if (args.Length != 0 && args[0] != "federation")
{
    return await PublicationCommands.RunAsync(publications, args).ConfigureAwait(false);
}

var settings = new SubscriptionSettings
{
    Separate = true,
    IsEnabled = options.GetValue("IsEnabled", true),
    Listen = options.GetSection("Listen").Get<string[]>() is { Length: > 0 } listen ? listen : ["127.0.0.1"],
    Domains = options.GetSection("Domains").Get<string[]>() ?? [],
    Port = options.GetValue("Port", 2097),
    Path = options["Path"] ?? SubscriptionDefaults.Path,
    Certificate = options["Certificate"] ?? string.Empty,
    CertificateKey = options["CertificateKey"] ?? string.Empty,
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
    Console.Error.WriteLine("Set Configs__Certificate and Configs__CertificateKey to PEM files.");
    return 2;
}

if (settings.Domains.Any(string.IsNullOrWhiteSpace))
{
    Console.Error.WriteLine("The configuration domains must not be empty.");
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
builder.AddStandaloneFederation(directory, "subscriptions", settings, publications);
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
app.MapFallback("{**path}", context =>
{
    if (context.Request.IsHttps && context.Request.Path == "/health" && HttpMethods.IsGet(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return Task.CompletedTask;
    }

    if (!context.Request.IsHttps || !settings.IsEnabled)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    return SubscriptionAnswer.WritePublishedConfigAsync(context, settings, scopes);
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
