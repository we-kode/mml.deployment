namespace Mml.Installer;

/// <summary>
/// The environment the tool is started in by mml.sh.
/// </summary>
public sealed record InstallerOptions
{
  /// <summary>
  /// The folder of the installation or the folder for a new one.
  /// </summary>
  public required string Folder { get; init; }

  /// <summary>
  /// The folders of the server, which are available at the same path.
  /// </summary>
  public IReadOnlyList<string> Mounts { get; init; } = [];

  /// <summary>
  /// The image of the tool.
  /// </summary>
  public string Image { get; init; } = string.Empty;

  /// <summary>
  /// The trusted root certificates of the server.
  /// </summary>
  public string RootCertificates { get; init; } = "/host-certs/ca-certificates.crt";

  /// <summary>
  /// The folder of certbot on the server.
  /// </summary>
  public string LetsEncrypt { get; init; } = "/etc/letsencrypt";

  /// <summary>
  /// The port of the web UI.
  /// </summary>
  public int Port { get; init; } = 8080;

  /// <summary>
  /// Whether the web UI is only reachable from the server itself.
  /// </summary>
  public bool LocalOnly { get; init; }

  /// <summary>
  /// The time without activity, after which the web UI ends.
  /// </summary>
  public TimeSpan IdleTime { get; init; } = TimeSpan.FromMinutes(30);

  /// <summary>
  /// Reads the options of the environment.
  /// </summary>
  public static InstallerOptions FromEnvironment()
  {
    var folder = Environment.GetEnvironmentVariable("MML_DIR") is { Length: > 0 } value ? value : Directory.GetCurrentDirectory();
    return new InstallerOptions
    {
      Folder = Path.GetFullPath(folder),
      Mounts = (Environment.GetEnvironmentVariable("MML_MOUNTS") ?? folder).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
      Image = Environment.GetEnvironmentVariable("MML_INSTALLER_IMAGE") ?? string.Empty
    };
  }
}
