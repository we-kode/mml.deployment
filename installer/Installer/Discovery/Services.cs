namespace Mml.Installer.Discovery;

/// <summary>
/// The services of the backend.
/// </summary>
public static class Services
{
  /// <summary>
  /// The container and compose service names by short name.
  /// </summary>
  public static readonly IReadOnlyDictionary<string, string> Containers = new Dictionary<string, string>
  {
    ["db"] = "wekode.mml.db",
    ["cache"] = "wekode.mml.cache",
    ["mbus"] = "wekode.mml.mbus",
    ["identity"] = "wekode.mml.identity",
    ["media"] = "wekode.mml.media",
    ["mediamtx"] = "wekode.mml.mediamtx",
    ["proxy"] = "wekode.mml.reverseproxy"
  };

  /// <summary>
  /// The variables with the image version of a service.
  /// </summary>
  public static readonly IReadOnlyDictionary<string, string> VersionVariables = new Dictionary<string, string>
  {
    ["cache"] = "REDIS_VERSION",
    ["mbus"] = "MBUS_VERSION",
    ["identity"] = "IDENTITY_VERSION",
    ["media"] = "MEDIA_VERSION",
    ["proxy"] = "NGINX_VERSION"
  };

  /// <summary>
  /// The services developed by MML.
  /// </summary>
  public static readonly IReadOnlyList<string> Applications = ["identity", "media"];

  /// <summary>
  /// Returns the image of an application.
  /// </summary>
  public static string ApplicationImage(string service, string version) => $"w3kod3/{Containers[service]}:{version}";
}
