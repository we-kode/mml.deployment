namespace Mml.Installer.Operations;

/// <summary>
/// An operation of the tool.
/// </summary>
public interface IOperation
{
  /// <summary>
  /// The kind it is requested by.
  /// </summary>
  string Kind { get; }

  /// <summary>
  /// Returns questions and steps without changing anything.
  /// </summary>
  Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken);
}
