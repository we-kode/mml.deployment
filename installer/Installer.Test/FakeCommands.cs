using Mml.Installer.Commands;

namespace Mml.Installer.Test;

/// <summary>
/// Records commands instead of running them.
/// </summary>
internal sealed class FakeCommands : ICommandRunner
{
  public List<string> Commands { get; } = [];

  public Func<string, CommandResult?> Answer { get; set; } = _ => null;

  public Task<CommandResult> Run(string file, IEnumerable<string> arguments, Stream? input = null, Stream? output = null, CancellationToken cancellationToken = default)
  {
    var command = $"{file} {string.Join(' ', arguments)}";
    Commands.Add(command);
    return Task.FromResult(Answer(command) ?? new CommandResult(0, string.Empty, string.Empty));
  }
}
