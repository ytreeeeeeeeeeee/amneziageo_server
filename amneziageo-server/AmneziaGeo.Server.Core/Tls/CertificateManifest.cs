using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AmneziaGeo.Server.Core.Tls;

/// <summary>
/// Reads the TLS catalog of a standalone service.
/// </summary>
public sealed class CertificateManifest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<TlsTransport>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private CertificateManifest(Dictionary<long, CertificateFiles> files, CertificateBinding[] bindings)
    {
        Files = new ReadOnlyDictionary<long, CertificateFiles>(files);
        Bindings = Array.AsReadOnly(bindings);
    }

    /// <summary>
    /// Certificate material paths by identifier.
    /// </summary>
    public IReadOnlyDictionary<long, CertificateFiles> Files { get; }

    /// <summary>
    /// Normalized listener assignments.
    /// </summary>
    public IReadOnlyList<CertificateBinding> Bindings { get; }

    /// <summary>
    /// Loads a certificate manifest.
    /// </summary>
    public static CertificateManifest Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var file = Path.GetFullPath(path);
        using var stream = File.OpenRead(file);
        var manifest = JsonSerializer.Deserialize<Definition>(stream, Json);
        if (manifest is not { Version: 1, Certificates: not null, Bindings: not null })
        {
            throw new InvalidDataException("The TLS manifest must contain version 1, certificates and bindings.");
        }

        var directory = Path.GetDirectoryName(file)!;
        var files = new Dictionary<long, CertificateFiles>();
        foreach (var (identifier, item) in manifest.Certificates)
        {
            if (!long.TryParse(identifier, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0
                || item is null || string.IsNullOrWhiteSpace(item.ChainPath))
            {
                throw new InvalidDataException("A TLS manifest certificate must have a positive identifier and a chain path.");
            }

            var chain = Path.GetFullPath(item.ChainPath, directory);
            var key = string.IsNullOrWhiteSpace(item.KeyPath) ? chain : Path.GetFullPath(item.KeyPath, directory);
            if (!files.TryAdd(id, new CertificateFiles(chain, key)))
            {
                throw new InvalidDataException("A TLS manifest certificate identifier is repeated.");
            }
        }

        var bindings = manifest.Bindings.Select(CertificateBindings.Normalize).Distinct().ToArray();
        _ = new CertificateBindings(bindings);
        if (bindings.Any(binding => !files.ContainsKey(binding.CertificateId)))
        {
            throw new InvalidDataException("A TLS manifest assignment refers to an unknown certificate identifier.");
        }

        return new CertificateManifest(files, bindings);
    }

    /// <summary>
    /// Writes a standalone TLS manifest.
    /// </summary>
    public static async Task WriteAsync(string path, IReadOnlyList<CertificateBinding> bindings,
        IReadOnlyDictionary<long, CertificateFiles> files, CancellationToken ct)
    {
        var file = Path.GetFullPath(path);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var definition = new Definition(1, files.ToDictionary(
            pair => pair.Key.ToString(CultureInfo.InvariantCulture),
            pair => (FilePaths?)new FilePaths(pair.Value.ChainPath, pair.Value.KeyPath)), bindings.ToArray());
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            var stream = new FileStream(temporary, options);
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, definition, Json, ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private sealed record Definition(int Version, Dictionary<string, FilePaths?> Certificates, CertificateBinding[] Bindings);

    private sealed record FilePaths(string ChainPath, string? KeyPath = null);
}
