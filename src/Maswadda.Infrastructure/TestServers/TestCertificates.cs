using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Maswadda.Application.TestServers;

namespace Maswadda.Infrastructure.TestServers;

/// <summary>Certificates as nginx reads them. Nothing is put into a certificate store of Windows, so the PC trusts none of them.</summary>
internal static class TestCertificates
{
    public static (string Certificate, string Key) Make(string name, TestCertificateKind kind)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Maswadda test certificate", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        if (kind == TestCertificateKind.WrongName)
        {
            names.AddDnsName("wrong-name.invalid");
        }
        else
        {
            names.AddDnsName($"{name}.localhost");
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        DateTimeOffset today = DateTimeOffset.UtcNow;
        using X509Certificate2 made = kind == TestCertificateKind.Expired
            ? request.CreateSelfSigned(today.AddDays(-30), today.AddDays(-1))
            : request.CreateSelfSigned(today.AddDays(-1), today.AddDays(7));
        return (made.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    /// <exception cref="TestServerException">The file or the password is wrong.</exception>
    public static (string Certificate, string Key) Read(OwnCertificate own)
    {
        X509Certificate2Collection all;
        try
        {
            if (new FileInfo(own.File) is not { Exists: true, Length: < 1024 * 1024 })
            {
                throw new TestServerException("The certificate file is not there, or is no .pfx file.");
            }

            // Ephemeral: Windows keeps no copy of the key.
            all = X509CertificateLoader.LoadPkcs12Collection(File.ReadAllBytes(own.File), own.Password, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException)
        {
            throw new TestServerException("The certificate could not be opened. Is the password right?");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TestServerException($"The certificate file could not be read: {ex.Message}", ex);
        }

        try
        {
            X509Certificate2 own1 = all.FirstOrDefault(c => c.HasPrivateKey) ?? throw new TestServerException("The .pfx file has no private key.");
            using AsymmetricAlgorithm key = (AsymmetricAlgorithm?)own1.GetRSAPrivateKey() ?? own1.GetECDsaPrivateKey() ?? throw new TestServerException("The key of this certificate is of a kind the card can't use. It takes RSA and ECDSA.");
            string chain = string.Join('\n', all.OrderBy(c => c == own1 ? 0 : 1).Select(c => c.ExportCertificatePem()));
            return (chain, KeyOf(key));
        }
        catch (CryptographicException ex)
        {
            throw new TestServerException("The key of the certificate can't be read out, and nginx needs it.", ex);
        }
        finally
        {
            foreach (X509Certificate2 one in all)
            {
                one.Dispose();
            }
        }
    }

    /// <summary>Windows gives such a key out only encrypted, so it is taken out with a password made up here and opened again.</summary>
    private static string KeyOf(AsymmetricAlgorithm key)
    {
        string once = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        byte[] closed = key.ExportEncryptedPkcs8PrivateKey(once, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1_000));
        using AsymmetricAlgorithm open = key is RSA ? RSA.Create() : ECDsa.Create();
        open.ImportEncryptedPkcs8PrivateKey(once, closed, out _);
        return open.ExportPkcs8PrivateKeyPem();
    }
}
