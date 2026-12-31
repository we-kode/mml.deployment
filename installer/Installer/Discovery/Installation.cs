using Mml.Installer.Configuration;

namespace Mml.Installer.Discovery;

/// <summary>
/// An installation of the backend on this server.
/// </summary>
public sealed class Installation
{
  /// <summary>
  /// The folder of the compose file.
  /// </summary>
  public required string Folder { get; init; }

  /// <summary>
  /// The project name of Docker Compose, if it is known.
  /// </summary>
  public string? Project { get; init; }

  /// <summary>
  /// The compose files, if they have no default name.
  /// </summary>
  public IReadOnlyList<string> ComposeFiles { get; init; } = [];

  /// <summary>
  /// The env file.
  /// </summary>
  public required string EnvPath { get; init; }

  /// <summary>
  /// The variables.
  /// </summary>
  public required EnvFile Env { get; init; }

  /// <summary>
  /// Whether all services belong to one compose file, so the tool can change them.
  /// </summary>
  public required bool Manageable { get; init; }

  /// <summary>
  /// The containers.
  /// </summary>
  public IReadOnlyList<ServiceState> Services { get; init; } = [];

  /// <summary>
  /// The folder with the state of the tool.
  /// </summary>
  public string StateFolder => Path.Combine(Folder, ".installer");

  /// <summary>
  /// The folder of the backups.
  /// </summary>
  public string BackupFolder => Path.Combine(Folder, "backups");

  /// <summary>
  /// The folder of exported files.
  /// </summary>
  public string ExportFolder => Path.Combine(Folder, "exports");

  /// <summary>
  /// The installed version: the one remembered by the tool, otherwise the lower version of Identity and Media.
  /// Null, if they are no release versions.
  /// </summary>
  public Version? Version
  {
    get
    {
      var versions = Discovery.Services.Applications.Select(VersionOf).ToList();
      if (versions.Contains(null))
      {
        return null;
      }

      // A release can change only the deployment files. The services do not show it then.
      var remembered = File.Exists(VersionPath) ? File.ReadAllText(VersionPath).Split(' ') : [];
      return remembered.Length == 3 && remembered[1..].SequenceEqual(versions.Select(version => version!.ToString())) && System.Version.TryParse(remembered[0], out var version) ? version : versions.Min();
    }
  }

  /// <summary>
  /// Whether the installed version is at least the given one. Unknown versions, e.g. of a development image, support everything.
  /// </summary>
  public bool Supports(string? from) => from is null || Version is not { } version || version >= System.Version.Parse(from);

  /// <summary>
  /// The major version of the PostgreSQL data or null, if there is none.
  /// </summary>
  public int? PostgresMajor
  {
    get
    {
      var file = Env.Get("PGDATA_VOL") is { Length: > 0 } ? Path.Combine(PathOf("PGDATA_VOL"), "PG_VERSION") : string.Empty;
      return File.Exists(file) && int.TryParse(File.ReadAllText(file).Trim(), out var major) ? major : null;
    }
  }

  private string VersionPath => Path.Combine(StateFolder, "version");

  /// <summary>
  /// Remembers the installed version for the current versions of Identity and Media.
  /// </summary>
  public void Remember(string version)
  {
    Directory.CreateDirectory(StateFolder);
    File.WriteAllText(VersionPath, string.Join(' ', Discovery.Services.Applications.Select(service => VersionOf(service)?.ToString()).Prepend(version)));
  }

  /// <summary>
  /// Forgets the remembered version, because other files are restored.
  /// </summary>
  public void Forget() => File.Delete(VersionPath);

  /// <summary>
  /// Returns the version of an application or null, if it is no release version.
  /// </summary>
  public Version? VersionOf(string service)
  {
    var value = Env.Get(Discovery.Services.VersionVariables[service]) is { Length: > 0 } configured
      ? configured
      : Services.FirstOrDefault(state => state.Name == service)?.Image.Split(':')[^1];
    return System.Version.TryParse(value, out var version) ? version : null;
  }

  /// <summary>
  /// Returns the full path of a variable with a path.
  /// </summary>
  public string PathOf(string key, string fallback = "")
  {
    var value = Env.Get(key) is { Length: > 0 } configured ? configured : fallback;
    return value.Length == 0 ? throw new InstallerException("error.missingVariable", key) : Path.GetFullPath(Path.Combine(Folder, value));
  }

  /// <summary>
  /// Returns the path of the appsettings of an application.
  /// </summary>
  public string AppSettings(string service) => PathOf(service == "identity" ? "IDENTITY_APPSETTINGS" : "MEDIA_APPSETTINGS");

  /// <summary>
  /// Reads the appsettings of an application.
  /// </summary>
  public JsonSettings ReadAppSettings(string service) => JsonSettings.Parse(File.ReadAllText(AppSettings(service)));

  /// <summary>
  /// Writes the changed variables.
  /// </summary>
  public void SaveEnv() => File.WriteAllText(EnvPath, Env.ToString());
}
