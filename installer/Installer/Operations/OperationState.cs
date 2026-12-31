namespace Mml.Installer.Operations;

/// <summary>
/// The progress of an operation.
/// </summary>
/// <param name="Kind">The kind of the operation.</param>
/// <param name="Status">One of running, done, failed or interrupted.</param>
/// <param name="Steps">The steps with their status.</param>
/// <param name="Log">The details.</param>
/// <param name="Error">The reason of a failure.</param>
/// <param name="CanRollBack">Whether a backup of the state before exists.</param>
/// <param name="Notes">Hints for the admin.</param>
/// <param name="Results">The created values.</param>
public sealed record OperationState(string Kind, string Status, IReadOnlyList<StepState> Steps, IReadOnlyList<string> Log, string? Error, bool CanRollBack, IReadOnlyList<Note> Notes, IReadOnlyList<ResultValue> Results);
