namespace Mml.Installer.Data;

/// <summary>
/// An image, which is loaded before the services are stopped.
/// </summary>
public sealed record PullImage
{
  /// <summary>
  /// The image with placeholders.
  /// </summary>
  public required string Image { get; init; }

  /// <summary>
  /// The image is only loaded, if all conditions match.
  /// </summary>
  public IReadOnlyList<Condition> When { get; init; } = [];
}
