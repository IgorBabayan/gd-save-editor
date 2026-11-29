using System.IO;
using System.Security.Cryptography;

namespace GD.SaveEditor.Services.Updates;

/// <summary>
/// Checks the detached signatures (<c>&lt;asset&gt;.sig</c>) that <c>.github/workflows/release-installer.yml</c> makes
/// with the <c>UPDATE_SIGNING_KEY</c> secret. They are made by <c>openssl dgst -sha256 -sign</c>, so an ECDSA signature
/// is DER encoded and an RSA signature uses PKCS#1 v1.5 padding. The matching public key (the <c>UPDATE_PUBLIC_KEY</c>
/// secret) is embedded into release builds as <see cref="EmbeddedKeyResourceName"/>.
/// </summary>
public sealed class UpdateSignatureVerifier : IDisposable
{
    /// <summary>Extension of the signature asset published next to every release file.</summary>
    public const string SignatureExtension = ".sig";

    /// <summary>Logical name of the embedded public key (see <c>GD.SaveEditor.csproj</c>).</summary>
    public const string EmbeddedKeyResourceName = "GD.SaveEditor.UpdatePublicKey.pem";

    /// <summary>Upper limit for a signature file; RSA-4096 signatures are 512 bytes, ECDSA ones far smaller.</summary>
    public const int MaxSignatureBytes = 2048;

    private const string PublicKeyLabel = "PUBLIC KEY";

    private readonly ECDsa? _ecdsa;
    private readonly RSA? _rsa;

    private UpdateSignatureVerifier(ECDsa? ecdsa, RSA? rsa)
    {
        _ecdsa = ecdsa;
        _rsa = rsa;
    }

    /// <summary><c>ECDSA</c> or <c>RSA</c>.</summary>
    public string Algorithm => _ecdsa is not null ? "ECDSA" : "RSA";

    /// <summary>
    /// Loads the public key embedded at build time, or returns <c>null</c> when the build has none
    /// (local and development builds).
    /// </summary>
    /// <exception cref="InvalidDataException">The embedded key is not a valid public key.</exception>
    public static UpdateSignatureVerifier? LoadEmbedded()
    {
        using var stream = typeof(UpdateSignatureVerifier).Assembly.GetManifestResourceStream(EmbeddedKeyResourceName);
        if (stream is null)
            return null;

        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        return string.IsNullOrWhiteSpace(text) ? null : FromPublicKey(text);
    }

    /// <summary>
    /// Reads an ECDSA or RSA public key: PEM with the <c>PUBLIC KEY</c> label (what <c>openssl pkey -pubout</c>
    /// writes) or the Base64 text between its header and footer.
    /// </summary>
    /// <exception cref="InvalidDataException">The text is not such a key.</exception>
    public static UpdateSignatureVerifier FromPublicKey(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var der = DecodeSubjectPublicKeyInfo(text);

        var ecdsa = ECDsa.Create();
        if (TryImport(ecdsa, der))
            return new UpdateSignatureVerifier(ecdsa, null);
        ecdsa.Dispose();

        var rsa = RSA.Create();
        if (TryImport(rsa, der))
            return new UpdateSignatureVerifier(null, rsa);
        rsa.Dispose();

        throw new InvalidDataException("The update public key is not an ECDSA or RSA public key.");
    }

    /// <summary>Checks <paramref name="signature"/> against the SHA-256 of the signed file.</summary>
    /// <param name="sha256">SHA-256 of the file (32 bytes), computed while it was verified anyway.</param>
    /// <param name="signature">Contents of the <c>.sig</c> asset.</param>
    public bool Verify(ReadOnlySpan<byte> sha256, ReadOnlySpan<byte> signature)
    {
        if (sha256.Length != SHA256.HashSizeInBytes)
            throw new ArgumentException($"Expected a {SHA256.HashSizeInBytes}-byte SHA-256 hash.", nameof(sha256));

        if (signature.IsEmpty || signature.Length > MaxSignatureBytes)
            return false;

        try
        {
            return _ecdsa is not null
                ? _ecdsa.VerifyHash(sha256, signature, DSASignatureFormat.Rfc3279DerSequence)
                : _rsa!.VerifyHash(sha256, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            // Malformed signature bytes.
            return false;
        }
    }

    public void Dispose()
    {
        _ecdsa?.Dispose();
        _rsa?.Dispose();
    }

    private static byte[] DecodeSubjectPublicKeyInfo(string text)
    {
        try
        {
            if (text.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                if (!PemEncoding.TryFind(text, out var fields))
                    throw new InvalidDataException("The update public key is not valid PEM.");

                var label = text.AsSpan()[fields.Label];
                if (!label.SequenceEqual(PublicKeyLabel))
                    throw new InvalidDataException(
                        $"The update public key must be a \"{PublicKeyLabel}\" PEM block, not \"{label}\".");

                return Convert.FromBase64String(text[fields.Base64Data]);
            }

            // Base64 only (the PEM body without its header and footer); Convert ignores the line breaks.
            return Convert.FromBase64String(text.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("The update public key is not PEM or Base64 text.", ex);
        }
    }

    private static bool TryImport(AsymmetricAlgorithm algorithm, byte[] der)
    {
        try
        {
            algorithm.ImportSubjectPublicKeyInfo(der, out var read);
            return read == der.Length;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
