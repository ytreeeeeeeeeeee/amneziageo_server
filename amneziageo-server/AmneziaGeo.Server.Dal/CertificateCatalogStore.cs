using CatalogCertificateFiles = AmneziaGeo.Server.Core.Tls.CertificateFiles;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Describes a stored TLS certificate.
/// </summary>
public sealed record CertificateCatalogItem(long Id, string Name, string ChainPath);

/// <summary>
/// Locates a certificate and its private key.
/// </summary>
public sealed class CertificateCatalogFiles
{
    /// <summary>
    /// ctor
    /// </summary>
    internal CertificateCatalogFiles(string chainPath, string keyPath)
    {
        ChainPath = chainPath;
        KeyPath = keyPath;
    }

    public string ChainPath { get; }

    [JsonIgnore]
    public string KeyPath { get; }
}

public enum CertificateCatalogOutcome
{
    Ok,
    Missing,
    Invalid,
    Conflict,
}

/// <summary>
/// Reports a certificate catalog change.
/// </summary>
public sealed record CertificateCatalogResult(CertificateCatalogOutcome Outcome, string Code = "", string Message = "",
    CertificateCatalogItem? Record = null, IReadOnlyList<CertificateBinding>? Bindings = null)
{
    public bool IsOk => Outcome == CertificateCatalogOutcome.Ok;
}

/// <summary>
/// Stores TLS certificates and listener assignments.
/// </summary>
public sealed class CertificateCatalogStore
{
    internal const int NameLength = 128;
    internal const int PathLength = 4096;
    private const int PemLength = 64 * 1024;

    private readonly AppDbContext _db;
    private readonly ILogger<CertificateCatalogStore> _logger;
    private readonly TimeProvider _clock;

    /// <summary>
    /// ctor
    /// </summary>
    public CertificateCatalogStore(AppDbContext db, ILogger<CertificateCatalogStore> logger, TimeProvider? clock = null)
    {
        _db = db;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<CertificateCatalogItem>> ListAsync(CancellationToken ct)
    {
        return await _db.Set<CertificateCatalogEntity>().AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new CertificateCatalogItem(row.Id, row.Name, row.ChainPath)).ToArrayAsync(ct).ConfigureAwait(false);
    }

    public Task<CertificateCatalogItem?> ReadAsync(long id, CancellationToken ct) =>
        _db.Set<CertificateCatalogEntity>().AsNoTracking().Where(row => row.Id == id)
            .Select(row => new CertificateCatalogItem(row.Id, row.Name, row.ChainPath)).SingleOrDefaultAsync(ct);

    public Task<CertificateCatalogFiles?> ReadFilesAsync(long id, CancellationToken ct) =>
        _db.Set<CertificateCatalogEntity>().AsNoTracking().Where(row => row.Id == id)
            .Select(row => new CertificateCatalogFiles(row.ChainPath, row.KeyPath)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<(CertificateBinding Binding, CatalogCertificateFiles Files)>> ListenerFilesAsync(CancellationToken ct)
    {
        var rows = await (from binding in _db.Set<CertificateBindingEntity>().AsNoTracking()
            join certificate in _db.Set<CertificateCatalogEntity>().AsNoTracking() on binding.CertificateId equals certificate.Id
            orderby binding.Transport, binding.Address, binding.Port, binding.ServerName
            select new
            {
                Binding = new CertificateBinding(binding.CertificateId, binding.Transport, binding.Address, binding.Port, binding.ServerName),
                Files = new CatalogCertificateFiles(certificate.ChainPath, certificate.KeyPath),
            }).ToArrayAsync(ct).ConfigureAwait(false);
        return rows.Select(row => (row.Binding, row.Files)).ToArray();
    }

    public Task<CertificateCatalogResult> AddAsync(string name, string chainPath, string keyPath, CancellationToken ct) =>
        _db.AloneAsync(() => WriteAsync(null, name, chainPath, keyPath, ct), ct);

    public Task<CertificateCatalogResult> ReplaceAsync(long id, string name, string chainPath, string keyPath, CancellationToken ct) =>
        _db.AloneAsync(() => WriteAsync(id, name, chainPath, keyPath, ct), ct);

    public Task<CertificateCatalogResult> DeleteAsync(long id, CancellationToken ct) =>
        _db.AloneAsync(() => RemoveAsync(id, ct), ct);

    public Task<IReadOnlyList<CertificateBinding>> BindingsAsync(CancellationToken ct) =>
        BindingsAsync(_db.Set<CertificateBindingEntity>(), ct);

    public Task<CertificateCatalogResult> BindAsync(CertificateBinding binding, CancellationToken ct, long? expectedCertificateId = null) =>
        _db.AloneAsync(() => BindCoreAsync(binding, expectedCertificateId, ct), ct);

    public Task<CertificateCatalogResult> UnbindAsync(CertificateBinding binding, CancellationToken ct) =>
        _db.AloneAsync(() => UnbindCoreAsync(binding, ct), ct);

    private async Task<CertificateCatalogResult> WriteAsync(long? id, string name, string chainPath, string keyPath, CancellationToken ct)
    {
        var title = name?.Trim() ?? string.Empty;
        if (title.Length is 0 or > NameLength || title.Any(char.IsControl))
        {
            return Invalid("bad-certificate-name", "Enter a certificate name.");
        }

        if (!ValidPath(chainPath) || !ValidPath(keyPath))
        {
            return Invalid("bad-certificate-path", "Enter absolute paths for the certificate and key.");
        }

        var row = id is { } heldId
            ? await _db.Set<CertificateCatalogEntity>().SingleOrDefaultAsync(one => one.Id == heldId, ct).ConfigureAwait(false)
            : new CertificateCatalogEntity();
        if (row is null)
        {
            return Missing();
        }

        using var certificate = Load(chainPath, keyPath, out var fault);
        if (certificate is null)
        {
            return fault!;
        }

        var bindings = await BindingsAsync(_db.Set<CertificateBindingEntity>().Where(binding => binding.CertificateId == row.Id), ct)
            .ConfigureAwait(false);
        var incompatible = bindings.Where(binding => !Covers(certificate, binding)).ToArray();
        if (incompatible.Length > 0)
        {
            return new(CertificateCatalogOutcome.Conflict, "certificate-name-mismatch",
                "The replacement certificate does not cover every assigned server name.", Bindings: incompatible);
        }

        row.Name = title;
        row.ChainPath = chainPath;
        row.KeyPath = keyPath;
        if (id is null)
        {
            _db.Add(row);
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new(CertificateCatalogOutcome.Ok, Record: Item(row), Bindings: bindings);
    }

    private async Task<CertificateCatalogResult> RemoveAsync(long id, CancellationToken ct)
    {
        var row = await _db.Set<CertificateCatalogEntity>().SingleOrDefaultAsync(one => one.Id == id, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Missing();
        }

        var bindings = await BindingsAsync(_db.Set<CertificateBindingEntity>().Where(binding => binding.CertificateId == id), ct)
            .ConfigureAwait(false);
        if (bindings.Count > 0)
        {
            return new(CertificateCatalogOutcome.Conflict, "certificate-in-use", "Remove or replace the certificate assignments first.",
                Item(row), bindings);
        }

        _db.Remove(row);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new(CertificateCatalogOutcome.Ok);
    }

    private async Task<CertificateCatalogResult> BindCoreAsync(CertificateBinding candidate, long? expected, CancellationToken ct)
    {
        var binding = Normalize(candidate);
        if (binding is null || expected is <= 0)
        {
            return Invalid("bad-certificate-binding", "Enter a TLS transport, listener address, port and server name.");
        }

        var held = await FindBindingAsync(binding, ct).ConfigureAwait(false);
        if (held?.CertificateId == binding.CertificateId)
        {
            return new(CertificateCatalogOutcome.Ok, Bindings: [binding]);
        }

        if (held?.CertificateId != expected)
        {
            return BindingConflict(held);
        }

        var row = await _db.Set<CertificateCatalogEntity>().AsNoTracking()
            .SingleOrDefaultAsync(one => one.Id == binding.CertificateId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Missing();
        }

        using var certificate = Load(row.ChainPath, row.KeyPath, out var fault);
        if (certificate is null)
        {
            return fault!;
        }

        if (!Covers(certificate, binding))
        {
            return Invalid("certificate-name-mismatch", "The certificate does not cover the assigned server name.");
        }

        if (held is null)
        {
            held = new CertificateBindingEntity
            {
                Transport = binding.Transport,
                Address = binding.Address,
                Port = binding.Port,
                ServerName = binding.ServerName,
                CertificateId = binding.CertificateId,
            };
            _db.Add(held);
        }
        else
        {
            held.CertificateId = binding.CertificateId;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new(CertificateCatalogOutcome.Ok, Record: Item(row), Bindings: [binding]);
    }

    private async Task<CertificateCatalogResult> UnbindCoreAsync(CertificateBinding candidate, CancellationToken ct)
    {
        var binding = Normalize(candidate);
        if (binding is null)
        {
            return Invalid("bad-certificate-binding", "Enter a TLS transport, listener address, port and server name.");
        }

        var held = await FindBindingAsync(binding, ct).ConfigureAwait(false);
        if (held is null)
        {
            return new(CertificateCatalogOutcome.Ok);
        }

        if (held.CertificateId != binding.CertificateId)
        {
            return BindingConflict(held);
        }

        _db.Remove(held);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new(CertificateCatalogOutcome.Ok);
    }

    private Task<CertificateBindingEntity?> FindBindingAsync(CertificateBinding binding, CancellationToken ct) =>
        _db.Set<CertificateBindingEntity>().SingleOrDefaultAsync(row => row.Transport == binding.Transport
            && row.Address == binding.Address && row.Port == binding.Port && row.ServerName == binding.ServerName, ct);

    private static async Task<IReadOnlyList<CertificateBinding>> BindingsAsync(IQueryable<CertificateBindingEntity> rows, CancellationToken ct)
    {
        return await rows.AsNoTracking().OrderBy(row => row.Transport).ThenBy(row => row.Address).ThenBy(row => row.Port)
            .ThenBy(row => row.ServerName)
            .Select(row => new CertificateBinding(row.CertificateId, row.Transport, row.Address, row.Port, row.ServerName))
            .ToArrayAsync(ct).ConfigureAwait(false);
    }

    private CertificateBinding? Normalize(CertificateBinding binding)
    {
        try
        {
            return CertificateBindings.Normalize(binding);
        }
        catch (ArgumentException ex)
        {
            _logger.LogDebug(ex, "Invalid TLS assignment");
            return null;
        }
    }

    private X509Certificate2? Load(string chainPath, string keyPath, out CertificateCatalogResult? fault)
    {
        try
        {
            var chain = ReadPem(chainPath);
            var key = chainPath == keyPath ? chain : ReadPem(keyPath);
            var certificate = new CertificateMaterial(chain, key).Load(_clock.GetUtcNow());
            fault = null;
            return certificate;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or CryptographicException)
        {
            _logger.LogDebug(ex, "TLS material could not be loaded");
            fault = Invalid("certificate-unreadable", "The certificate and key must be readable, matching and valid now.");
            return null;
        }
    }

    private static string ReadPem(string path)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[PemLength + 1];
        var length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length == buffer.Length)
        {
            throw new InvalidDataException("A TLS material file exceeds its size limit.");
        }

        return new string(buffer, 0, length);
    }

    private static bool ValidPath(string? path) => path is { Length: > 0 and <= PathLength }
        && !path.Any(char.IsControl) && Path.IsPathFullyQualified(path);

    private static bool Covers(X509Certificate2 certificate, CertificateBinding binding) =>
        binding.ServerName.Length == 0 || CertificateMaterial.Covers(certificate, binding.ServerName);

    private static CertificateCatalogItem Item(CertificateCatalogEntity row) => new(row.Id, row.Name, row.ChainPath);

    private static CertificateCatalogResult Missing() => new(CertificateCatalogOutcome.Missing,
        "unknown-certificate", "The certificate was not found.");

    private static CertificateCatalogResult Invalid(string code, string message) => new(CertificateCatalogOutcome.Invalid, code, message);

    private static CertificateCatalogResult BindingConflict(CertificateBindingEntity? held) =>
        new(CertificateCatalogOutcome.Conflict, "certificate-binding-conflict", "This TLS listener assignment has changed.",
            Bindings: held is null ? [] : [new CertificateBinding(held.CertificateId, held.Transport, held.Address, held.Port, held.ServerName)]);
}
