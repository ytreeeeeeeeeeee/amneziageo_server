using System.Security.Cryptography;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.DataProtection;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class FederationReplicaProtection(IDataProtectionProvider provider, ILogger<FederationReplicaProtection> logger)
{
    internal string Protect(string tokenHash, string body) => For(tokenHash).Protect(body);

    internal string? Read(string tokenHash, string stored)
    {
        try
        {
            return For(tokenHash).Unprotect(stored);
        }
        catch (CryptographicException ex)
        {
            logger.LogWarning(ex, "Could not read the stored federation replica");
            return null;
        }
    }

    private IDataProtector For(string tokenHash) => provider.CreateProtector("AmneziaGeo.Federation.Replica.v1", tokenHash);
}

internal static class FederationReplicaServices
{
    internal static void AddFederationReplicas(this WebApplicationBuilder builder, string? stateDirectory = null)
    {
        var database = builder.Configuration["Database:Path"] is { Length: > 0 } path ? path : ServerDatabase.DefaultPath();
        var state = stateDirectory ?? Path.GetDirectoryName(Path.GetFullPath(database))!;
        builder.AddFederationKeys(state);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddSingleton<FederationReplicaProtection>();
        builder.Services.AddSingleton<LinkedProfileChanges>();
        builder.Services.AddScoped<FederationReplicaSync>();
    }

    internal static void AddFederationKeys(this WebApplicationBuilder builder, string stateDirectory)
    {
        var directory = Path.Combine(stateDirectory, "federation-keys");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        builder.Services.AddDataProtection().SetApplicationName("AmneziaGeo.Federation")
            .PersistKeysToFileSystem(new DirectoryInfo(directory));
    }
}
