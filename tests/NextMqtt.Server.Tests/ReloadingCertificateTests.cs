using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NextMqtt.Server.Networking;

namespace NextMqtt.Server.Tests;

/// <summary>Checks certificate reloading and failure fallback.</summary>
public sealed class ReloadingCertificateTests : IDisposable
{
    /// <summary>Temporary directory for PEM files.</summary>
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "nextmqtt-tls-" + Guid.NewGuid().ToString("N"));

    /// <summary>Certificate path used by the provider.</summary>
    private string CertificatePath => Path.Combine(_directory, "server.pem");

    /// <summary>Private key path used by the provider.</summary>
    private string KeyPath => Path.Combine(_directory, "server.key");

    /// <summary>Removes the temporary directory.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>A replaced file is picked up and an invalid file keeps the old certificate.</summary>
    [Fact]
    public void Reload_swaps_the_certificate_and_keeps_the_last_good_one()
    {
        Directory.CreateDirectory(_directory);
        WriteCertificate("first");
        using var provider = new ReloadingCertificate(CertificatePath, KeyPath, null, "localhost", 0);

        var first = Assert.IsType<CertificateSnapshot>(provider.Current).Certificate.Thumbprint;

        WriteCertificate("second");
        provider.ReloadNow();

        var second = Assert.IsType<CertificateSnapshot>(provider.Current).Certificate.Thumbprint;
        Assert.NotEqual(first, second);

        File.WriteAllText(CertificatePath, "not a certificate");
        provider.ReloadNow();

        Assert.Equal(second, Assert.IsType<CertificateSnapshot>(provider.Current).Certificate.Thumbprint);
    }

    /// <summary>Writes a self-signed certificate and its PKCS#8 key as PEM files.</summary>
    /// <param name="name">Common name for the generated certificate.</param>
    private void WriteCertificate(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=" + name,
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));

        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(1));

        File.WriteAllText(CertificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(KeyPath, key.ExportPkcs8PrivateKeyPem());
    }
}
