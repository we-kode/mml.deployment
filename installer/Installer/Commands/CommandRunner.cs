using System.Diagnostics;

namespace Mml.Installer.Commands;

/// <inheritdoc/>
public sealed class CommandRunner : ICommandRunner
{
  /// <inheritdoc/>
  public async Task<CommandResult> Run(string file, IEnumerable<string> arguments, Stream? input = null, Stream? output = null, CancellationToken cancellationToken = default)
  {
    var start = new ProcessStartInfo(file, arguments)
    {
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true
    };
    using var process = Process.Start(start)!;
    try
    {
      var error = process.StandardError.ReadToEndAsync(cancellationToken);
      var text = output is null ? process.StandardOutput.ReadToEndAsync(cancellationToken) : null;
      var copy = output is null ? Task.CompletedTask : process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
      await Write(process, input, cancellationToken);
      await copy;
      var result = text is null ? string.Empty : await text;
      var errorText = await error;
      await process.WaitForExitAsync(cancellationToken);
      return new CommandResult(process.ExitCode, result, errorText);
    }
    catch (OperationCanceledException)
    {
      process.Kill(true);
      throw;
    }
  }

  private static async Task Write(Process process, Stream? input, CancellationToken cancellationToken)
  {
    try
    {
      if (input is not null)
      {
        await input.CopyToAsync(process.StandardInput.BaseStream, cancellationToken);
      }

      process.StandardInput.Close();
    }
    catch (IOException)
    {
      // The program ended before it read its whole input, its exit code tells why.
    }
  }
}
