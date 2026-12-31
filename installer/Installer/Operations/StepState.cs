namespace Mml.Installer.Operations;

/// <summary>
/// The progress of a step.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Status">One of open, running, done or failed.</param>
/// <param name="Docs">The page of the documentation.</param>
public sealed record StepState(string Title, string Status, string? Docs);
