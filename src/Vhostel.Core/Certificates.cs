using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Vhostel.Core;

public sealed record CertificateFiles(string Certificate, string Key);

/**
 * <summary>
 * Issues site certificates from a certificate authority unique to this computer.
 * The authority's private key is encrypted for the current Windows account.
 * </summary>
 */
public sealed class Certificates(Home home)
{
    private const string AuthorityName = "CN=Vhostel Local CA, O=Vhostel";

    private string AuthorityFile => Path.Combine(home.Certs, "vhostel-ca.crt");
    private string AuthorityKeyFile => Path.Combine(home.Certs, "vhostel-ca.key.bin");

    public CertificateFiles Ensure(string[] names)
    {
        var files = new CertificateFiles(Path.Combine(home.Certs, names[0] + ".crt"), Path.Combine(home.Certs, names[0] + ".key"));
        using var authority = Authority();
        if (IsCurrent(files, names, authority))
        {
            return files;
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={names[0]}", key, HashAlgorithmName.SHA256);
        var alternatives = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
        {
            alternatives.AddDnsName(name);
        }

        request.CertificateExtensions.Add(alternatives.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));

        var now = DateTimeOffset.UtcNow;
        using var certificate = request.Create(authority, now.AddDays(-1), now.AddDays(397), RandomNumberGenerator.GetBytes(16));
        File.WriteAllText(files.Key, key.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(files.Certificate, certificate.ExportCertificatePem());
        return files;
    }

    /** <summary>Combines public authorities with the local one, so PHP can call both external services and local sites.</summary> */
    public void WriteBundle()
    {
        using var authority = Authority();
        var source = Path.Combine(home.Certs, "cacert.pem");
        if (File.Exists(source))
        {
            var content = File.ReadAllText(source) + "\n" + authority.ExportCertificatePem() + "\n";
            var target = Path.Combine(home.Certs, "ca-bundle.pem");
            if (!File.Exists(target) || File.ReadAllText(target) != content)
            {
                File.WriteAllText(target, content);
            }
        }
    }

    public bool IsTrusted()
    {
        using var authority = Authority();
        using var store = OpenStore(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, authority.Thumbprint, false).Count > 0;
    }

    /** <summary>Adds the authority to the current user's trusted roots; Windows asks for confirmation.</summary> */
    public void Trust()
    {
        using var authority = Authority();
        using var publicOnly = X509CertificateLoader.LoadCertificate(authority.RawData);
        using var store = OpenStore(OpenFlags.ReadWrite);
        try
        {
            store.Add(publicOnly);
        }
        catch (CryptographicException exception)
        {
            throw new VhostelException("Certyfikat nie został dodany do zaufanych.", exception);
        }
    }

    public void Untrust()
    {
        using var authority = Authority();
        using var store = OpenStore(OpenFlags.ReadWrite);
        store.RemoveRange(store.Certificates.Find(X509FindType.FindByThumbprint, authority.Thumbprint, false));
    }

    private X509Certificate2 Authority()
    {
        if (File.Exists(AuthorityFile) && File.Exists(AuthorityKeyFile))
        {
            try
            {
                using var stored = X509CertificateLoader.LoadCertificateFromFile(AuthorityFile);
                using var key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(ProtectedData.Unprotect(File.ReadAllBytes(AuthorityKeyFile), null, DataProtectionScope.CurrentUser), out _);
                return stored.CopyWithPrivateKey(key);
            }
            catch (CryptographicException exception)
            {
                throw new VhostelException($"Nie można odczytać lokalnego urzędu certyfikacji. Usuń pliki {AuthorityFile} i {AuthorityKeyFile}, aby utworzyć nowy.", exception);
            }
        }

        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(AuthorityName, newKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        var authority = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        File.WriteAllBytes(AuthorityKeyFile, ProtectedData.Protect(newKey.ExportPkcs8PrivateKey(), null, DataProtectionScope.CurrentUser));
        File.WriteAllText(AuthorityFile, authority.ExportCertificatePem());
        return authority;
    }

    private static bool IsCurrent(CertificateFiles files, string[] names, X509Certificate2 authority)
    {
        if (!File.Exists(files.Certificate) || !File.Exists(files.Key))
        {
            return false;
        }

        using var certificate = X509CertificateLoader.LoadCertificateFromFile(files.Certificate);
        var present = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames()).ToHashSet();
        var issuer = certificate.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().FirstOrDefault()?.KeyIdentifier;
        var authorityKey = authority.Extensions.OfType<X509SubjectKeyIdentifierExtension>().First().SubjectKeyIdentifierBytes;
        return certificate.NotAfter > DateTime.Now.AddDays(30) && present.SetEquals(names)
            && issuer is { } id && id.Span.SequenceEqual(authorityKey.Span);
    }

    private static X509Store OpenStore(OpenFlags flags)
    {
        var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(flags);
        return store;
    }
}
