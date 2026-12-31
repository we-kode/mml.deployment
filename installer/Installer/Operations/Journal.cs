namespace Mml.Installer.Operations;

/// <summary>
/// The stored progress of an unfinished operation.
/// </summary>
public sealed record Journal
{
  /// <summary>
  /// The request without passwords.
  /// </summary>
  public required OperationRequest Request { get; init; }

  /// <summary>
  /// The version before the operation.
  /// </summary>
  public string? From { get; init; }

  /// <summary>
  /// The backup of the state before the operation.
  /// </summary>
  public string? Backup { get; init; }

  /// <summary>
  /// The ids of the finished steps.
  /// </summary>
  public IReadOnlyList<string> Completed { get; init; } = [];
}
