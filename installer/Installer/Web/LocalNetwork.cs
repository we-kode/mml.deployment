using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Mml.Installer.Web;

/// <summary>
/// Recognizes requests of the local network.
/// </summary>
public static class LocalNetwork
{
  private static readonly IPNetwork[] Networks =
  [
    IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("fc00::/7"), IPNetwork.Parse("fe80::/10")
  ];

  /// <summary>
  /// Whether an address belongs to the local network.
  /// </summary>
  public static bool Contains(IPAddress? address)
  {
    if (address is null)
    {
      return false;
    }

    var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : new IPAddress(address.GetAddressBytes());
    return IPAddress.IsLoopback(plain) || Networks.Any(network => network.Contains(plain));
  }

  /// <summary>
  /// Whether the host of a request is an address or the name of this server. Other names may be a DNS rebinding attack.
  /// </summary>
  public static bool IsOwnHost(string host) =>
    IPAddress.TryParse(host.Trim('[', ']'), out _) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) || host.Equals($"{Environment.MachineName}.local", StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// Returns the addresses of this server in the local network without the networks of Docker.
  /// </summary>
  public static IEnumerable<string> Addresses() => NetworkInterface.GetAllNetworkInterfaces()
    .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback && !network.Name.StartsWith("docker") && !network.Name.StartsWith("br-") && !network.Name.StartsWith("veth"))
    .SelectMany(network => network.GetIPProperties().UnicastAddresses)
    .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
    .Select(address => address.Address.ToString());
}
