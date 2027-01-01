namespace Mml.Installer.Operations;

/// <summary>
/// The request of an admin.
/// </summary>
public sealed record OperationRequest
{
  /// <summary>
  /// The kind of the operation, e.g. update.
  /// </summary>
  public required string Kind { get; init; }

  /// <summary>
  /// The guide or backup.
  /// </summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>
  /// The answers by the key of their field.
  /// </summary>
  public IReadOnlyDictionary<string, string> Answers { get; init; } = new Dictionary<string, string>();
}
