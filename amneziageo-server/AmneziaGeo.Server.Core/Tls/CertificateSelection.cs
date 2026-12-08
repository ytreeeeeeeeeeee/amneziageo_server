using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Serialization;

namespace AmneziaGeo.Server.Core.Tls;

/// <summary>
/// Locates a certificate chain and its key.
/// </summary>
public sealed record CertificateFiles(string ChainPath, [property: JsonIgnore] string KeyPath);

/// <summary>
/// Holds the certificate presented by a TLS listener.
/// </summary>
public sealed record SelectedCertificate(X509Certificate2 Certificate, SslStreamCertificateContext Context, IReadOnlyList<string> PublicChain);

/// <summary>
/// Describes a listener assignment and its active certificate.
/// </summary>
public sealed record CertificateAssignment(CertificateBinding Binding, CertificateFiles? Files, SelectedCertificate? Certificate);

/// <summary>
/// Resolves certificates for TLS handshakes.
/// </summary>
public sealed class CertificateSelection
{
    private readonly Action<Exception, long>? _onError;
    private readonly TimeProvider _clock;
    private readonly Lock _sync = new();
    private readonly HashSet<long> _reported = [];
    private State _current = new([], new Dictionary<long, Entry>());

    /// <summary>
    /// ctor
    /// </summary>
    public CertificateSelection(Action<Exception, long>? onError = null, TimeProvider? clock = null)
    {
        _onError = onError;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Updates the certificate assignments and material.
    /// </summary>
    public bool Update(IEnumerable<CertificateBinding> bindings, IReadOnlyDictionary<long, CertificateFiles> files)
    {
        var items = bindings.Select(CertificateBindings.Normalize).Distinct().ToArray();
        lock (_sync)
        {
            var held = _current;
            var entries = new Dictionary<long, Entry>();
            var now = _clock.GetUtcNow();
            var failed = new HashSet<long>();
            var groups = items.GroupBy(binding => binding.CertificateId);
            foreach (var group in groups)
            {
                var old = held.Entries.GetValueOrDefault(group.Key);
                try
                {
                    if (!files.TryGetValue(group.Key, out var source))
                    {
                        throw new InvalidDataException("The assigned certificate files are missing.");
                    }

                    var entry = Load(source, old, group, now);
                    entries.Add(group.Key, entry);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or ArgumentException or InvalidOperationException)
                {
                    failed.Add(group.Key);
                    if (_reported.Add(group.Key))
                    {
                        _onError?.Invoke(ex, group.Key);
                    }
                    if (old is not null && Valid(old.Credential.Certificate, group, now))
                    {
                        entries.Add(group.Key, old);
                    }
                }
            }

            _reported.IntersectWith(failed);
            if (held.Bindings.SequenceEqual(items) && held.Entries.Count == entries.Count
                && entries.All(pair => ReferenceEquals(pair.Value, held.Entries.GetValueOrDefault(pair.Key))))
            {
                return false;
            }

            Volatile.Write(ref _current, new State(items, entries));
        }

        return true;
    }

    /// <summary>
    /// Exports the active assignment snapshot.
    /// </summary>
    public IReadOnlyList<CertificateAssignment> Assignments()
    {
        var state = Volatile.Read(ref _current);
        return state.Bindings.Select(binding => new CertificateAssignment(binding,
            state.Entries.GetValueOrDefault(binding.CertificateId)?.Files, Get(state, binding))).ToArray();
    }

    /// <summary>
    /// Resolves the selected certificate or the existing listener identity.
    /// </summary>
    public T? Resolve<T>(TlsTransport transport, IPEndPoint? local, string? serverName, Func<SelectedCertificate, T> assigned,
        Func<T?> legacyDefault, Func<T?>? legacyNamed = null) where T : class
    {
        var state = Volatile.Read(ref _current);
        if (state.Rules.PickNamed(transport, local?.Address, local?.Port ?? 0, serverName) is { } named)
        {
            return Get(state, named) is { } certificate ? assigned(certificate) : null;
        }

        if (legacyNamed?.Invoke() is { } legacy)
        {
            return legacy;
        }

        if (state.Rules.PickDefault(transport, local?.Address, local?.Port ?? 0) is { } fallback)
        {
            return Get(state, fallback) is { } certificate ? assigned(certificate) : null;
        }

        return legacyDefault();
    }

    /// <summary>
    /// Resolves an explicit assignment with its chain.
    /// </summary>
    public SelectedCertificate? Find(TlsTransport transport, IPEndPoint? local, string? serverName, bool defaultBinding)
    {
        var state = Volatile.Read(ref _current);
        var binding = defaultBinding ? state.Rules.PickDefault(transport, local?.Address, local?.Port ?? 0)
            : state.Rules.PickNamed(transport, local?.Address, local?.Port ?? 0, serverName);
        return binding is null ? null : Get(state, binding);
    }

    /// <summary>
    /// Finds the assignments for a service identity.
    /// </summary>
    public IReadOnlyList<SelectedCertificate?> Candidates(TlsTransport transport, int port, IPAddress? local,
        string? serverName, bool includeDefault)
    {
        var state = Volatile.Read(ref _current);
        var addresses = new List<IPAddress?> { local };
        if (local is null)
        {
            addresses.AddRange(state.Bindings.Where(binding => binding.Transport == transport && binding.Port == port)
                .Select(binding => IPAddress.TryParse(binding.Address, out var address) ? address : null)
                .OfType<IPAddress>().Distinct());
        }

        return addresses.Select(address => state.Rules.PickNamed(transport, address, port, serverName)
                ?? (includeDefault ? state.Rules.PickDefault(transport, address, port) : null))
            .OfType<CertificateBinding>().Distinct().Select(binding => Get(state, binding)).ToArray();
    }

    public bool Has(TlsTransport transport, IPEndPoint? local) =>
        Volatile.Read(ref _current).Rules.Has(transport, local?.Address, local?.Port ?? 0);

    private SelectedCertificate? Get(State state, CertificateBinding binding)
    {
        var credential = state.Entries.GetValueOrDefault(binding.CertificateId)?.Credential;
        return credential is not null && credential.Certificate.NotAfter.ToUniversalTime() > _clock.GetUtcNow().UtcDateTime ? credential : null;
    }

    private static Entry Load(CertificateFiles files, Entry? old, IEnumerable<CertificateBinding> bindings, DateTimeOffset now)
    {
        var chain = Read(files.ChainPath);
        var key = files.KeyPath == files.ChainPath ? chain : Read(files.KeyPath);
        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chain + "\0" + key)));
        if (old is not null && old.Files == files && old.Stamp == stamp && Valid(old.Credential.Certificate, bindings, now))
        {
            return old;
        }

        var certificate = new CertificateMaterial(chain, key).Load(now);
        var certificates = new X509Certificate2Collection();
        var transferred = false;
        try
        {
            if (!Valid(certificate, bindings, now))
            {
                throw new CryptographicException("The certificate does not cover its assigned server names.");
            }

            certificates.ImportFromPem(chain);
            var intermediates = new X509Certificate2Collection();
            foreach (var item in certificates)
            {
                if (!item.RawData.AsSpan().SequenceEqual(certificate.RawData))
                {
                    intermediates.Add(item);
                }
            }

            var context = SslStreamCertificateContext.Create(certificate, intermediates, offline: true);
            var publicChain = certificates.Cast<X509Certificate2>().Select(item => item.ExportCertificatePem()).ToArray();
            transferred = true;
            return new Entry(files, stamp, new SelectedCertificate(certificate, context, publicChain));
        }
        finally
        {
            foreach (var item in certificates)
            {
                item.Dispose();
            }

            if (!transferred)
            {
                certificate.Dispose();
            }
        }
    }

    private static bool Valid(X509Certificate2 certificate, IEnumerable<CertificateBinding> bindings, DateTimeOffset now) =>
        certificate.NotBefore.ToUniversalTime() <= now.UtcDateTime && now.UtcDateTime < certificate.NotAfter.ToUniversalTime()
        && bindings.All(binding => binding.ServerName.Length == 0 || CertificateMaterial.Covers(certificate, binding.ServerName));

    private static string Read(string path)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[64 * 1024 + 1];
        var length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length == buffer.Length)
        {
            throw new InvalidDataException("A TLS material file exceeds its size limit.");
        }

        return new string(buffer, 0, length);
    }

    private sealed record Entry(CertificateFiles Files, string Stamp, SelectedCertificate Credential);

    private sealed record State(IReadOnlyList<CertificateBinding> Bindings, IReadOnlyDictionary<long, Entry> Entries)
    {
        public CertificateBindings Rules { get; } = new(Bindings);
    }
}
