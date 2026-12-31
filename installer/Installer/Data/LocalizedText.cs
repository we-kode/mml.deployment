namespace Mml.Installer.Data;

/// <summary>
/// A text in several languages.
/// </summary>
public sealed class LocalizedText : Dictionary<string, string>
{
  /// <summary>
  /// Returns the text of a language, English if it is missing.
  /// </summary>
  public string In(string language) => TryGetValue(language, out var text) ? text : this["en"];
}
