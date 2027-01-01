using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Mml.Installer.Web;

namespace Mml.Installer.Test;

public class TemporaryCertificateTests
{
  [Fact]
  public void CertificateBelongsToTheAddressesOfTheServer()
  {
    using var certificate = TemporaryCertificate.Create(["192.168.1.10", "10.0.0.2"]);

    var names = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
    Assert.Equal([IPAddress.Parse("192.168.1.10"), IPAddress.Parse("10.0.0.2")], names.EnumerateIPAddresses().Where(address => address.AddressFamily == AddressFamily.InterNetwork));
    Assert.True(certificate.HasPrivateKey);
    Assert.True(certificate.NotAfter < DateTime.Now.AddDays(8));
    Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", TemporaryCertificate.Fingerprint(certificate));
  }

  [Fact]
  public void EveryStartHasAnotherCertificate()
  {
    using var first = TemporaryCertificate.Create([]);
    using var second = TemporaryCertificate.Create([]);
    Assert.NotEqual(TemporaryCertificate.Fingerprint(first), TemporaryCertificate.Fingerprint(second));
  }
}
