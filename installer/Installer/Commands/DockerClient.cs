using Mml.Installer.Discovery;

namespace Mml.Installer.Commands;

/// <summary>
/// Runs commands of Docker and Docker Compose.
/// </summary>
public sealed class DockerClient(ICommandRunner commands)
{
  /// <summary>
  /// Runs a Docker command and returns its output.
  /// </summary>
  public async Task<string> Run(IEnumerable<string> arguments, Stream? input = null, Stream? output = null, CancellationToken cancellationToken = default)
  {
    var result = await Try(arguments, input, output, cancellationToken);
    return result.ExitCode == 0 ? result.Output : throw new InstallerException("error.command", LastLines(result.Error.Length > 0 ? result.Error : result.Output));
  }

  /// <summary>
  /// Runs a Docker command and returns its result.
  /// </summary>
  public Task<CommandResult> Try(IEnumerable<string> arguments, Stream? input = null, Stream? output = null, CancellationToken cancellationToken = default) =>
    commands.Run("docker", arguments, input, output, cancellationToken);

  /// <summary>
  /// Runs a Docker Compose command for an installation.
  /// </summary>
  public Task<string> Compose(Installation installation, IEnumerable<string> arguments, CancellationToken cancellationToken = default)
  {
    List<string> all = ["compose", "--ansi", "never", "--progress", "plain", "--project-directory", installation.Folder];
    if (installation.Project is { } project)
    {
      all.AddRange(["-p", project]);
    }

    IEnumerable<string> files = installation.ComposeFiles;
    if (installation.ComposeFiles.Count == 0)
    {
      files = new[] { "docker-compose", "compose" }.SelectMany(name => new[] { $"{name}.yml", $"{name}.yaml", $"{name}.override.yml", $"{name}.override.yaml" })
        .Select(name => Path.Combine(installation.Folder, name)).Where(File.Exists);
    }

    all.AddRange(files.SelectMany(file => new[] { "-f", file }));
    all.AddRange(["--env-file", installation.EnvPath]);
    return Run([.. all, .. arguments], cancellationToken: cancellationToken);
  }

  /// <summary>
  /// Loads an image, if it is not available on the server.
  /// </summary>
  public async Task Pull(string image, CancellationToken cancellationToken)
  {
    if ((await Try(["image", "inspect", "--format", "{{.Id}}", image], cancellationToken: cancellationToken)).ExitCode != 0)
    {
      await Run(["pull", "--quiet", image], cancellationToken: cancellationToken);
    }
  }

  private static string LastLines(string text) => string.Join('\n', text.Trim().Split('\n').TakeLast(8));
}
