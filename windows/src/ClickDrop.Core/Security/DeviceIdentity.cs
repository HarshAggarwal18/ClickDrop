using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ClickDrop.Core.Security;

/// <summary>
/// This device's key pair and self-signed certificate. Devices recognise each other by a "pin":
/// the SHA-256 of the certificate's public key, exchanged once during pairing.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    public DeviceIdentity(X509Certificate2 certificate)
    {
        if (!certificate.HasPrivateKey) throw new ArgumentException("The identity certificate needs its private key.");
        Certificate = certificate;
        Pin = Pins.Of(certificate);
    }

    public X509Certificate2 Certificate { get; }

    public string Pin { get; }

    public string ShortId => Pins.Short(Pin);

    /// <summary>Creates a new P-256 key and a long-lived self-signed certificate, returned as PKCS#12 bytes.</summary>
    public static byte[] CreatePkcs12()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=ClickDrop device", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2") }, critical: false));
        using X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddYears(30));
        return cert.Export(X509ContentType.Pkcs12);
    }

    public static DeviceIdentity FromPkcs12(byte[] pkcs12, X509KeyStorageFlags flags)
    {
        X509Certificate2 cert = X509CertificateLoader.LoadPkcs12(pkcs12, password: null, flags);
        return new DeviceIdentity(cert);
    }

    public void Dispose() => Certificate.Dispose();
}

public static class Pins
{
    /// <summary>Lower-case hex SHA-256 of the certificate's SubjectPublicKeyInfo.</summary>
    public static string Of(X509Certificate certificate)
    {
        if (certificate is X509Certificate2 c2) return OfV2(c2);
        using X509Certificate2 copy = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return OfV2(copy);
    }

    private static string OfV2(X509Certificate2 certificate)
    {
        byte[] spki = certificate.PublicKey.ExportSubjectPublicKeyInfo();
        return Convert.ToHexStringLower(SHA256.HashData(spki));
    }

    /// <summary>First 16 hex characters of a pin; used only as a hint in discovery packets.</summary>
    public static string Short(string pin) => pin.Length >= 16 ? pin[..16] : pin;

    public static bool IsWellFormed(string? pin)
    {
        if (pin is null || pin.Length != 64) return false;
        foreach (char c in pin)
        {
            bool hex = c is >= '0' and <= '9' or >= 'a' and <= 'f';
            if (!hex) return false;
        }
        return true;
    }

    public static bool Equal(string a, string b) =>
        a.Length == b.Length && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(a), System.Text.Encoding.ASCII.GetBytes(b));
}
