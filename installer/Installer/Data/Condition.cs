namespace Mml.Installer.Data;

/// <summary>
/// Compares a text with placeholders.
/// </summary>
public sealed record Condition
{
  /// <summary>
  /// The text with placeholders.
  /// </summary>
  public required string Value { get; init; }

  /// <summary>
  /// The expected text.
  /// </summary>
  public string? Is { get; init; }

  /// <summary>
  /// The text, which is not allowed.
  /// </summary>
  public string? Not { get; init; }

  /// <summary>
  /// Checks the resolved text.
  /// </summary>
  public bool Matches(string value) => (Is is null || value == Is) && (Not is null || value != Not);
}
