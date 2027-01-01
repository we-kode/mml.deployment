namespace Mml.Installer.Data;

/// <summary>
/// The images and upgrade steps of a version.
/// </summary>
public sealed record VersionData
{
  /// <summary>
  /// The version.
  /// </summary>
  public required string Version { get; init; }

  /// <summary>
  /// The page with the changes.
  /// </summary>
  public string? Docs { get; init; }

  /// <summary>
  /// The image versions by variable of the env file.
  /// </summary>
  public IReadOnlyDictionary<string, string> Images { get; init; } = new Dictionary<string, string>();

  /// <summary>
  /// The major version of PostgreSQL of new installations.
  /// </summary>
  public int PostgresMajor { get; init; }

  /// <summary>
  /// Services, which have to be updated to this version at the same time.
  /// </summary>
  public IReadOnlyList<string> Together { get; init; } = [];

  /// <summary>
  /// Further images, which are loaded before the services are stopped.
  /// </summary>
  public IReadOnlyList<PullImage> Pull { get; init; } = [];

  /// <summary>
  /// Questions of the upgrade.
  /// </summary>
  public IReadOnlyList<Field> Questions { get; init; } = [];

  /// <summary>
  /// Steps of the upgrade from the version before.
  /// </summary>
  public IReadOnlyList<Step> Steps { get; init; } = [];
}
