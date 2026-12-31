using Mml.Installer.Data;

namespace Mml.Installer.Operations;

/// <summary>
/// The questions and steps of an operation.
/// </summary>
public sealed record OperationPlan
{
  /// <summary>
  /// The questions.
  /// </summary>
  public IReadOnlyList<Field> Fields { get; init; } = [];

  /// <summary>
  /// The current values and defaults of the questions.
  /// </summary>
  public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

  /// <summary>
  /// Defaults, which have to stay the same, if the operation is interrupted and continued.
  /// </summary>
  public IReadOnlyDictionary<string, string> Decided { get; init; } = new Dictionary<string, string>();

  /// <summary>
  /// The errors by the key of the question. General errors have an empty key.
  /// </summary>
  public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();

  /// <summary>
  /// Hints for the admin.
  /// </summary>
  public IReadOnlyList<Note> Notes { get; init; } = [];

  /// <summary>
  /// The steps.
  /// </summary>
  public IReadOnlyList<PlannedStep> Steps { get; init; } = [];
}
