namespace Mml.Installer.Data;

/// <summary>
/// A guided change of a running installation.
/// </summary>
public sealed record Guide
{
  /// <summary>
  /// The unique name.
  /// </summary>
  public required string Id { get; init; }

  /// <summary>
  /// The first version, which supports it. Empty for all.
  /// </summary>
  public string? From { get; init; }

  /// <summary>
  /// The title.
  /// </summary>
  public required LocalizedText Title { get; init; }

  /// <summary>
  /// A short description.
  /// </summary>
  public required LocalizedText Text { get; init; }

  /// <summary>
  /// The page of the documentation.
  /// </summary>
  public string? Docs { get; init; }

  /// <summary>
  /// The questions.
  /// </summary>
  public IReadOnlyList<Field> Questions { get; init; } = [];

  /// <summary>
  /// The changes.
  /// </summary>
  public IReadOnlyList<Step> Steps { get; init; } = [];
}
