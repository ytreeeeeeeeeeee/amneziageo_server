using System.Security.Cryptography;

namespace AmneziaGeo.Server.Api.Updates;

/// <summary>
/// Checks that a manifest was signed with the key of the releases.
/// </summary>
public static class UpdateSignature
{
    /// <summary>
    /// The public key the releases of the panel are signed with.
    /// </summary>
    public const string Published = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE3N4sNJRbDe6FKfWwWKQb3lat8Gfe
        wMlBlY1vCoI/6vfjDj/wABdlK/64T19FBkaDK9asiH8ZSckPrMPtYNDCGw==
        -----END PUBLIC KEY-----
        """;

    public const string TestPublic = """
        -----BEGIN PUBLIC KEY-----
        MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA7I5O/67U0PQGZCVi8ATB
        /TN57w8uGM22xdfoM2UI5t7kG/Emnws7htTPKEvxHZ0mXlblwA6dfVMeqEy4y4xF
        4DMtlykBzMbbcq8tJED+bkisfuiAXB3udP7O3uUbrETrYNf8lBgWXOxtNhvdztNd
        gMLIcAJ0l3nReXQqIUlkXcUsihx7VZHBJuYDhTdVK+CdWnfl1YnPISxx5X6nsYXi
        SOInJSyhPVD/z1WM2v2hN8Gk/QdpvD/FEEMnMiDyJ5AnIPE6HblIGbd6pIAboBmE
        eOxepGNbphFTy+Djd+7S/Ib4sEY8+W4RoIf0/88gpazjldQ1WNipZqxlC6I6RI3r
        XajIt0UvxfSTPQ6bmX+VxuYOI5AH6zNPAyrnNWh1I8b06F0eC01bSxpQoVJHd4lf
        czIoUgct9VsNAGGf2NpXXEg/cUT9o+32NYFeKbdfe+KASxSQ/Mj5oAULnXWnqfzS
        pgBeijBtL1sjllpWG1cH1Wk+1cvgmzrQNmxAExmnfMsVAgMBAAE=
        -----END PUBLIC KEY-----
        """;

    public static bool HoldsTest(byte[] data, byte[] signature, string key)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(key);

        return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>
    /// The largest signature the panel reads, in bytes.
    /// </summary>
    public const int MaxSize = 1024;

    /// <summary>
    /// Returns the public key manifests are checked against, empty when the panel holds none.
    /// </summary>
    public static string Key(UpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.Key.Length > 0 ? File.ReadAllText(options.Key) : Published;
    }

    /// <summary>
    /// Tells whether a signature over data was made with the private half of a key.
    /// </summary>
    public static bool Holds(byte[] data, byte[] signature, string key)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(signature);

        using var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(key);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            throw new InvalidDataException("the key of the releases does not read as an EC public key in PEM", ex);
        }

        return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }
}
