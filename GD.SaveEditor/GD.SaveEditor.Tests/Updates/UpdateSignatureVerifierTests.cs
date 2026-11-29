using System.Security.Cryptography;
using GD.SaveEditor.Services.Updates;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Updates;

/// <summary>
/// The release workflow signs with <c>openssl dgst -sha256 -sign</c>; the fixtures in <c>Fixtures/updates</c> were made
/// that way (the private keys were thrown away), so these tests prove the updater accepts what the workflow produces.
/// </summary>
public sealed class UpdateSignatureVerifierTests
{
    private static string Fixture(string name) => Path.Combine(Fixtures.Root, "updates", name);

    private static byte[] InstallerHash => SHA256.HashData(File.ReadAllBytes(Fixture("installer.bin")));

    [Theory]
    [InlineData("ecdsa-public.pem", "installer.bin.ecdsa.sig", "ECDSA")]
    [InlineData("rsa-public.pem", "installer.bin.rsa.sig", "RSA")]
    public void Verify_AcceptsOpensslSignatures(string publicKey, string signature, string algorithm)
    {
        using var verifier = UpdateSignatureVerifier.FromPublicKey(File.ReadAllText(Fixture(publicKey)));

        Assert.Equal(algorithm, verifier.Algorithm);
        Assert.True(verifier.Verify(InstallerHash, File.ReadAllBytes(Fixture(signature))));
    }

    [Theory]
    [InlineData("ecdsa-public.pem", "installer.bin.ecdsa.sig")]
    [InlineData("rsa-public.pem", "installer.bin.rsa.sig")]
    public void Verify_RejectsAChangedInstaller(string publicKey, string signature)
    {
        using var verifier = UpdateSignatureVerifier.FromPublicKey(File.ReadAllText(Fixture(publicKey)));
        var changed = File.ReadAllBytes(Fixture("installer.bin"));
        changed[0] ^= 1;

        Assert.False(verifier.Verify(SHA256.HashData(changed), File.ReadAllBytes(Fixture(signature))));
    }

    [Fact]
    public void Verify_RejectsASignatureOfAnotherKey()
    {
        using var verifier = UpdateSignatureVerifier.FromPublicKey(File.ReadAllText(Fixture("ecdsa-public.pem")));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signature = other.SignHash(InstallerHash, DSASignatureFormat.Rfc3279DerSequence);

        Assert.False(verifier.Verify(InstallerHash, signature));
    }

    [Fact]
    public void Verify_RejectsTheRsaSignatureWithTheEcdsaKey()
    {
        using var verifier = UpdateSignatureVerifier.FromPublicKey(File.ReadAllText(Fixture("ecdsa-public.pem")));

        Assert.False(verifier.Verify(InstallerHash, File.ReadAllBytes(Fixture("installer.bin.rsa.sig"))));
    }

    [Fact]
    public void Verify_AcceptsSignaturesMadeLikeTheWorkflow_Ecdsa()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var verifier = UpdateSignatureVerifier.FromPublicKey(key.ExportSubjectPublicKeyInfoPem());
        var hash = SHA256.HashData("update"u8);

        Assert.True(verifier.Verify(hash, key.SignHash(hash, DSASignatureFormat.Rfc3279DerSequence)));
    }

    [Fact]
    public void Verify_AcceptsSignaturesMadeLikeTheWorkflow_Rsa()
    {
        using var key = RSA.Create(3072);
        using var verifier = UpdateSignatureVerifier.FromPublicKey(key.ExportSubjectPublicKeyInfoPem());
        var hash = SHA256.HashData("update"u8);

        Assert.True(verifier.Verify(hash, key.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
    }

    [Fact]
    public void Verify_RejectsEmptyMalformedAndOversizedSignatures()
    {
        using var verifier = UpdateSignatureVerifier.FromPublicKey(File.ReadAllText(Fixture("ecdsa-public.pem")));

        Assert.False(verifier.Verify(InstallerHash, []));
        Assert.False(verifier.Verify(InstallerHash, [0x30, 0x02, 0xFF]));
        Assert.False(verifier.Verify(InstallerHash, new byte[UpdateSignatureVerifier.MaxSignatureBytes + 1]));
    }

    [Fact]
    public void Verify_RequiresASha256Hash()
    {
        using var verifier = UpdateSignatureVerifier.FromPublicKey(File.ReadAllText(Fixture("ecdsa-public.pem")));

        Assert.Throws<ArgumentException>(() => verifier.Verify(new byte[20], File.ReadAllBytes(Fixture("installer.bin.ecdsa.sig"))));
    }

    [Fact]
    public void FromPublicKey_AcceptsTheBase64BodyWithoutPemHeaders()
    {
        var body = string.Join('\n', File.ReadAllLines(Fixture("ecdsa-public.pem")).Where(l => !l.StartsWith("-----")));
        using var verifier = UpdateSignatureVerifier.FromPublicKey("  " + body + "\r\n");

        Assert.True(verifier.Verify(InstallerHash, File.ReadAllBytes(Fixture("installer.bin.ecdsa.sig"))));
    }

    [Fact]
    public void FromPublicKey_RejectsAPrivateKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.FromPublicKey(key.ExportPkcs8PrivateKeyPem()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    [InlineData("AAAA")]
    [InlineData("-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----")]
    public void FromPublicKey_RejectsInvalidText(string text)
    {
        Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.FromPublicKey(text));
    }

    [Fact]
    public void LoadEmbedded_ReturnsNothingOrAUsableKey()
    {
        // Test builds have no embedded key unless UpdatePublicKey.pem was written next to the project.
        using var verifier = UpdateSignatureVerifier.LoadEmbedded();

        if (verifier is not null)
            Assert.Contains(verifier.Algorithm, new[] { "ECDSA", "RSA" });
    }

    [Fact]
    public void FindSignatureUrl_PicksTheSigOfTheInstaller()
    {
        var assets = new[]
        {
            Asset("GD.SaveEditor-Setup-0.1.9.exe"),
            Asset("GD.SaveEditor-0.1.9-linux-x64.tar.gz.sig"),
            Asset("gd.saveeditor-setup-0.1.9.EXE.SIG")
        };

        var url = GitHubUpdateService.FindSignatureUrl(assets, "GD.SaveEditor-Setup-0.1.9.exe");

        Assert.Equal(new Uri("https://example.test/gd.saveeditor-setup-0.1.9.EXE.SIG"), url);
    }

    [Fact]
    public void FindSignatureUrl_ReturnsNullForUnsignedReleases()
    {
        var assets = new[]
        {
            Asset("GD.SaveEditor-Setup-0.1.9.exe"),
            new GitHubUpdateService.AssetDto("GD.SaveEditor-Setup-0.1.9.exe.sig", "not a url", 72, null)
        };

        Assert.Null(GitHubUpdateService.FindSignatureUrl(assets[..1], "GD.SaveEditor-Setup-0.1.9.exe"));
        Assert.Null(GitHubUpdateService.FindSignatureUrl(assets, "GD.SaveEditor-Setup-0.1.9.exe"));
    }

    [Fact]
    public void UpdateInfo_HasNoSignatureByDefault()
    {
        var update = new UpdateInfo(new Version(0, 1, 9), "setup.exe", new Uri("https://example.test/setup.exe"), 1, null, null);

        Assert.Null(update.SignatureUrl);
    }

    private static GitHubUpdateService.AssetDto Asset(string name) =>
        new(name, "https://example.test/" + name, 72, null);
}
