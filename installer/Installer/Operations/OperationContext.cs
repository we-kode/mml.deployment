using System.Text.Json.Serialization;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// The state shared by the steps of an operation.
/// </summary>
public sealed class OperationContext(Catalog catalog, string language)
{
  /// <summary>
  /// The language of the admin.
  /// </summary>
  public string Language { get; } = language;

  /// <summary>
  /// The found installation.
  /// </summary>
  public Installation? Installation { get; set; }

  /// <summary>
  /// The version before an interrupted update.
  /// </summary>
  public string? From { get; set; }

  /// <summary>
  /// The backup created by the operation.
  /// </summary>
  public string? Backup { get; set; }

  /// <summary>
  /// Whether an interrupted operation is continued.
  /// </summary>
  public bool Resuming { get; init; }

  /// <summary>
  /// The created values.
  /// </summary>
  public List<ResultValue> Results { get; } = [];

  /// <summary>
  /// Receives details of the progress.
  /// </summary>
  [JsonIgnore]
  public Action<string> Log { get; set; } = _ => { };

  /// <summary>
  /// Returns the installation or an error, if the tool can not change it.
  /// </summary>
  public Installation Manageable => Installation is not { } installation ? throw new InstallerException("error.notInstalled")
    : installation.Manageable ? installation : throw new InstallerException("error.notManageable");

  /// <summary>
  /// Returns a text in the language of the admin.
  /// </summary>
  public string Text(string key, params object[] arguments) => catalog.Text(Language, key, arguments);
}
