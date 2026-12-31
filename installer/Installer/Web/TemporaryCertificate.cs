using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Mml.Installer.Web;

/// <summary>
/// The self-signed certificate of the web UI. It only exists in memory while the tool runs.
/// </summary>
public static class TemporaryCertificate
{
  /// <summary>
  /// Creates a certificate for the addresses and the name of this server.
  /// </summary>
  public static X509Certificate2 Create(IEnumerable<string> addresses)
  {
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest("CN=My Media Lib Installer", key, HashAlgorithmName.SHA256);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName(Environment.MachineName);
    foreach (var address in addresses)
    {
      names.AddIpAddress(IPAddress.Parse(address));
    }

    request.CertificateExtensions.Add(names.Build());
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
    // Windows can not use the key of a new certificate for TLS directly.
    return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
  }

  /// <summary>
  /// Returns the SHA-256 fingerprint the way browsers show it.
  /// </summary>
  public static string Fingerprint(X509Certificate2 certificate) => string.Join(':', certificate.GetCertHashString(HashAlgorithmName.SHA256).Chunk(2).Select(pair => new string(pair)));
}
