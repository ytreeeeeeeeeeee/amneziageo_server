using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationSignedMessage(Guid SenderId, string Payload, string Signature);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationMessage(
    int Version, Guid SenderId, Guid RecipientId, string LinkId, long Revision,
    DateTimeOffset SentAt, string Nonce, string? ReplyTo, FederationCatalog[] Catalogs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? AcceptOriginals = null);

internal sealed class FederationSignatures(ILogger<FederationSignatures> logger)
{
    internal static readonly TimeSpan MessageLifetime = TimeSpan.FromMinutes(3);

    internal const int MaxPayloadBytes = 45 * 1024;
    private const string Curve = "1.2.840.10045.3.1.7";

    internal static string LinkId(string invitationToken) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes("ageo-federation-link-v1:" + invitationToken)));

    internal static string PublicKey(FederationSigningIdentity identity)
    {
        using var signer = ECDsa.Create();
        signer.ImportPkcs8PrivateKey(identity.SigningKey, out _);
        return Base64Url.EncodeToString(signer.ExportSubjectPublicKeyInfo());
    }

    internal byte[]? ReadPublicKey(string value)
    {
        if (value is not { Length: > 0 and <= 128 } || !UrlCharacters(value))
        {
            return null;
        }

        try
        {
            var key = Base64Url.DecodeFromChars(value);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(key, out var read);
            return read == key.Length && verifier.ExportParameters(false).Curve.Oid.Value == Curve ? key : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            logger.LogDebug(ex, "Invalid federation public key");
            return null;
        }
    }

    internal static FederationSignedMessage Sign(
        FederationSigningIdentity identity, Guid recipientId, string linkId, long revision,
        DateTimeOffset now, FederationCatalog[] catalogs, string? replyTo = null, string? nonce = null, string[]? acceptOriginals = null)
    {
        var message = new FederationMessage(1, identity.ServerId, recipientId, linkId, revision, now,
            nonce ?? NewNonce(), replyTo, catalogs, acceptOriginals);
        return SignDocument(identity, message);
    }

    internal FederationMessage? Verify(
        FederationSignedMessage? signed, FederationExchangeState peer, Guid recipientId, DateTimeOffset now)
    {
        var message = VerifyDocument<FederationMessage>(signed, peer, MaxPayloadBytes);
        return message is { Version: 1, Revision: > 0 } && message.SenderId == signed!.SenderId
            && message.RecipientId == recipientId && message.LinkId == peer.Credentials!.LinkId
            && Fresh(message.SentAt, now)
            && ValidNonce(message.Nonce) && (message.ReplyTo is null || ValidNonce(message.ReplyTo))
            && ValidAcceptance(message.AcceptOriginals) && FederationCatalogContract.Valid(message.Catalogs) ? message : null;
    }

    internal static bool ValidAcceptance(string[]? roles) => roles is null || roles.Length <= 2
        && roles.All(role => role is "subscriptions" or "amnezia")
        && roles.Distinct(StringComparer.Ordinal).Count() == roles.Length;

    internal static FederationSignedMessage SignDocument<T>(FederationSigningIdentity identity, T message) =>
        SignBytes(identity, JsonSerializer.SerializeToUtf8Bytes(message, FederationProtocol.Json));

    internal static FederationSignedMessage SignBytes(FederationSigningIdentity identity, ReadOnlySpan<byte> bytes)
    {
        using var signer = ECDsa.Create();
        signer.ImportPkcs8PrivateKey(identity.SigningKey, out _);
        var signature = signer.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new FederationSignedMessage(identity.ServerId, Base64Url.EncodeToString(bytes), Base64Url.EncodeToString(signature));
    }

    internal T? VerifyDocument<T>(FederationSignedMessage? signed, FederationExchangeState peer, int maxPayloadBytes)
        where T : class =>
        peer.Credentials is { } link && signed?.SenderId == peer.Peer.Id
            ? VerifyDocument<T>(signed, link.PeerKey, maxPayloadBytes) : null;

    internal T? VerifyDocument<T>(FederationSignedMessage? signed, byte[] key, int maxPayloadBytes)
        where T : class
    {
        if (signed is null
            || signed.Payload is not { Length: > 0 } || signed.Payload.Length > (maxPayloadBytes * 4 + 2) / 3
            || signed.Signature is not { Length: 86 } || !UrlCharacters(signed.Payload) || !UrlCharacters(signed.Signature))
        {
            return null;
        }

        try
        {
            var bytes = Base64Url.DecodeFromChars(signed.Payload);
            var signature = Base64Url.DecodeFromChars(signed.Signature);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(key, out var read);
            if (read != key.Length || bytes.Length > maxPayloadBytes
                || !verifier.VerifyData(bytes, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return null;
            }

            return JsonSerializer.Deserialize<T>(bytes, FederationProtocol.Json);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            logger.LogDebug(ex, "Invalid federation message");
            return null;
        }
    }

    internal static bool Fresh(DateTimeOffset sent, DateTimeOffset now) =>
        sent >= now - MessageLifetime && sent <= now + MessageLifetime;

    internal static string NewNonce() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    internal static bool ValidNonce(string? value) => value is { Length: 22 } && UrlCharacters(value);

    private static bool UrlCharacters(string value) =>
        value.All(one => char.IsAsciiLetterOrDigit(one) || one is '_' or '-');
}
