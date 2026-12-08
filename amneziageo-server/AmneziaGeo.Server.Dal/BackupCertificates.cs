using CatalogFiles = AmneziaGeo.Server.Core.Tls.CertificateFiles;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// Validates the TLS assignments of a database backup.
/// </summary>
internal static class BackupCertificates
{
    /// <summary>
    /// Returns the first fault in the assigned certificate material.
    /// </summary>
    public static DatabaseVerdict? Fault(SqliteConnection connection, string migration, IReadOnlyCollection<string> tables)
    {
        var hasCatalog = tables.Contains("CertificateCatalog");
        var hasBindings = tables.Contains("CertificateBindings");
        if (!hasCatalog || !hasBindings)
        {
            return hasCatalog || hasBindings || string.CompareOrdinal(migration, "20261203170000_CertificateCatalog") >= 0
                ? new DatabaseVerdict(DatabaseCheck.Damaged, "the backup is missing the TLS catalog tables") : null;
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT b.CertificateId, b.Transport, b.Address, b.Port, b.ServerName, c.ChainPath, c.KeyPath
            FROM CertificateBindings b LEFT JOIN CertificateCatalog c ON c.Id = b.CertificateId
            ORDER BY b.CertificateId
            """;
        using var rows = command.ExecuteReader();
        var bindings = new List<CertificateBinding>();
        var files = new Dictionary<long, CatalogFiles>();
        while (rows.Read())
        {
            var id = rows.GetInt64(0);
            if (rows.IsDBNull(5) || rows.IsDBNull(6))
            {
                return Unavailable(id);
            }

            if (!Enum.TryParse<TlsTransport>(rows.GetString(1), ignoreCase: true, out var transport))
            {
                return BadBindings();
            }

            var chain = rows.GetString(5);
            var key = rows.GetString(6);
            files.TryAdd(id, new CatalogFiles(chain, key.Length == 0 ? chain : key));
            bindings.Add(new CertificateBinding(id, transport, rows.GetString(2), rows.GetInt32(3), rows.GetString(4)));
        }

        var unavailable = default(long?);
        try
        {
            var selection = new CertificateSelection((_, id) => unavailable ??= id);
            selection.Update(bindings, files);
        }
        catch (ArgumentException ex)
        {
            System.Diagnostics.Trace.TraceWarning("{0}", ex);
            return BadBindings();
        }

        return unavailable is { } failed ? Unavailable(failed) : null;
    }

    private static DatabaseVerdict Unavailable(long id) => new("backup-certificate-unavailable",
        $"The backup assigns TLS certificate {id}. Its certificate and key must be available, valid and cover its assigned names on this host.");

    private static DatabaseVerdict BadBindings() => new("backup-certificate-bindings", "The backup contains invalid TLS certificate assignments.");
}
