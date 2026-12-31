namespace Mml.Installer.Data;

/// <summary>
/// One change of a version or guide.
/// </summary>
public sealed record Step
{
  /// <summary>
  /// The unique name inside its file.
  /// </summary>
  public required string Id { get; init; }

  /// <summary>
  /// The kind of the change, see the readme of the installer.
  /// </summary>
  public required string Type { get; init; }

  /// <summary>
  /// The title shown to the admin.
  /// </summary>
  public required LocalizedText Title { get; init; }

  /// <summary>
  /// The page of the documentation.
  /// </summary>
  public string? Docs { get; init; }

  /// <summary>
  /// When the step runs: empty while the services are stopped, database when only the database is started again, after when everything works again.
  /// </summary>
  public string Phase { get; init; } = string.Empty;

  /// <summary>
  /// The step is only executed, if all conditions match.
  /// </summary>
  public IReadOnlyList<Condition> When { get; init; } = [];

  /// <summary>
  /// The variable, setting or queue.
  /// </summary>
  public string Key { get; init; } = string.Empty;

  /// <summary>
  /// The new value, name, address or statement.
  /// </summary>
  public string Value { get; init; } = string.Empty;

  /// <summary>
  /// The identity or media appsettings or database.
  /// </summary>
  public string Service { get; init; } = string.Empty;

  /// <summary>
  /// The path of a file or folder.
  /// </summary>
  public string Path { get; init; } = string.Empty;

  /// <summary>
  /// The file mode, e.g. 700.
  /// </summary>
  public string Mode { get; init; } = string.Empty;

  /// <summary>
  /// The services to start again.
  /// </summary>
  public IReadOnlyList<string> Services { get; init; } = [];
}
