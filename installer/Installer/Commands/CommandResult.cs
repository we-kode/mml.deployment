namespace Mml.Installer.Commands;

/// <summary>
/// The result of a program.
/// </summary>
public sealed record CommandResult(int ExitCode, string Output, string Error);
