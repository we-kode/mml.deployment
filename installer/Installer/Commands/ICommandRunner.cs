namespace Mml.Installer.Commands;

/// <summary>
/// Runs programs without a shell.
/// </summary>
public interface ICommandRunner
{
  /// <summary>
  /// Runs a program and waits for its end.
  /// </summary>
  /// <param name="file">The program.</param>
  /// <param name="arguments">The arguments, passed on unchanged.</param>
  /// <param name="input">Optional input of the program.</param>
  /// <param name="output">Optional target of the output. The result contains no output then.</param>
  /// <param name="cancellationToken">Stops the program.</param>
  Task<CommandResult> Run(string file, IEnumerable<string> arguments, Stream? input = null, Stream? output = null, CancellationToken cancellationToken = default);
}
