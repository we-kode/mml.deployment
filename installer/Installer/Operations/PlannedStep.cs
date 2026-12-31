using System.Text.Json.Serialization;

namespace Mml.Installer.Operations;

/// <summary>
/// A step of an operation.
/// </summary>
/// <param name="Id">The unique name.</param>
/// <param name="Title">The title.</param>
/// <param name="Run">Executes the step.</param>
/// <param name="Docs">The page of the documentation.</param>
public sealed record PlannedStep(string Id, string Title, [property: JsonIgnore] Func<CancellationToken, Task> Run, string? Docs = null);
