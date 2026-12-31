namespace Mml.Installer;

/// <summary>
/// An expected error with a text of the text files.
/// </summary>
/// <param name="key">The key of the text.</param>
/// <param name="arguments">The values of the text.</param>
public sealed class InstallerException(string key, params object[] arguments) : Exception(key)
{
  /// <summary>
  /// The key of the text.
  /// </summary>
  public string Key { get; } = key;

  /// <summary>
  /// The values of the text.
  /// </summary>
  public object[] Arguments { get; } = arguments;
}
