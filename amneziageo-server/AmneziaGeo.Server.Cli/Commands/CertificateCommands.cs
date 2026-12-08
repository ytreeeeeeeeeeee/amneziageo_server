using System.Globalization;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Cli.Commands;

/// <summary>
/// Reads and changes certificates in the shared catalog.
/// </summary>
public static class CertificateCommands
{
    /// <summary>
    /// Runs one certificate command.
    /// </summary>
    public static async Task<int> RunAsync(Context context, Arguments args, CancellationToken ct)
    {
        var catalog = context.Certificates;
        var id = Number(args.At(2));
        var name = args.Value("name") ?? string.Empty;
        var certificate = args.Value("certificate") ?? string.Empty;
        var key = args.Value("key") ?? certificate;

        switch (args.At(1))
        {
            case "list":
                foreach (var item in await catalog.ListAsync(ct).ConfigureAwait(false))
                {
                    Terminal.Say(FormattableString.Invariant($"{item.Id}  {item.Name}  {item.ChainPath}"));
                }

                return 0;
            case "add":
                return Report(await catalog.AddAsync(name, certificate, key, ct).ConfigureAwait(false));
            case "replace" when id > 0:
                return Report(await catalog.ReplaceAsync(id, name, certificate, key, ct).ConfigureAwait(false));
            case "remove" when id > 0:
                return Report(await catalog.DeleteAsync(id, ct).ConfigureAwait(false));
            case "issue":
                return Report(await IssueAsync(context, args, ct).ConfigureAwait(false));
            case "manifest" when args.At(2) is { Length: > 0 } output:
                return await ExportAsync(catalog, output, args, ct).ConfigureAwait(false);
            case "bindings":
                WriteBindings(await catalog.BindingsAsync(ct).ConfigureAwait(false));
                return 0;
            case "bind" when id > 0 && Binding(id, args) is { } binding:
                var expected = args.Has("replace") ? Number(args.Value("replace")) : (long?)null;
                return Report(await catalog.BindAsync(binding, ct, expected).ConfigureAwait(false));
            case "unbind" when id > 0 && Binding(id, args) is { } existing:
                return Report(await catalog.UnbindAsync(existing, ct).ConfigureAwait(false));
            default:
                Terminal.Fail("certificate list | add | replace <id> | remove <id> | issue | manifest <file> --transport <tcp|quic> --port <port> | bindings | bind <id> | unbind <id>");
                return 2;
        }
    }

    private static Task<CertificateCatalogResult> IssueAsync(Context context, Arguments args, CancellationToken ct)
    {
        var directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(context.Path))!, "tls-certificates");
        var identities = (args.Value("names") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var days = int.TryParse(args.Value("days"), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
        return CertificateCatalogIssuer.IssueAsync(context.Certificates, directory, args.Value("name") ?? string.Empty, identities, days, ct);
    }

    private static async Task<int> ExportAsync(CertificateCatalogStore catalog, string output, Arguments args, CancellationToken ct)
    {
        if (Binding(1, args) is not { Port: >= 1 and <= 65535 } filter)
        {
            Terminal.Fail("Enter a TLS transport and port.");
            return 2;
        }

        var rows = await catalog.ListenerFilesAsync(ct).ConfigureAwait(false);
        var selected = rows.Where(row => row.Binding.Transport == filter.Transport && row.Binding.Port == filter.Port).ToArray();
        await CertificateManifest.WriteAsync(output, selected.Select(row => row.Binding).ToArray(),
            selected.GroupBy(row => row.Binding.CertificateId).ToDictionary(group => group.Key, group => group.First().Files), ct)
            .ConfigureAwait(false);
        return 0;
    }

    private static CertificateBinding? Binding(long id, Arguments args)
    {
        if (!int.TryParse(args.Value("port"), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return null;
        }

        var transport = args.Value("transport") switch { "tcp" => TlsTransport.Tcp, "quic" => TlsTransport.Udp, _ => (TlsTransport?)null };
        return transport is { } value ? new(id, value, args.Value("address") ?? "*", port, args.Value("sni") ?? string.Empty) : null;
    }

    private static long Number(string? text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static int Report(CertificateCatalogResult result)
    {
        if (!result.IsOk)
        {
            Terminal.Fail(result.Message);
            WriteBindings(result.Bindings ?? []);
            return 1;
        }

        if (result.Record is { } item)
        {
            Terminal.Say(FormattableString.Invariant($"{item.Id}  {item.Name}"));
        }

        WriteBindings(result.Bindings ?? []);
        return 0;
    }

    private static void WriteBindings(IEnumerable<CertificateBinding> bindings)
    {
        foreach (var binding in bindings)
        {
            var name = binding.ServerName.Length == 0 ? "(default)" : binding.ServerName;
            Terminal.Say(FormattableString.Invariant($"{binding.CertificateId}  {binding.Transport}  {binding.Address}  {binding.Port}  {name}"));
        }
    }
}
