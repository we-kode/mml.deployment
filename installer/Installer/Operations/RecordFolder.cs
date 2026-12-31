using Mml.Installer.Commands;

namespace Mml.Installer.Operations;

/// <summary>
/// Changes the folder of the records. The files of the old folder are never changed.
/// </summary>
public sealed class RecordFolder(DockerClient docker, InstallerOptions options)
{
  // The copy starts from the beginning after an interruption, because an incomplete file can not be recognized by its time.
  private const string CopyScript = """
    set -e
    chown "$1" /to
    need=$(( $(du -sm /from | cut -f1) - $(du -sm /to | cut -f1) ))
    [ "$(df --output=avail -m /to | tail -n 1)" -gt "$need" ] || { echo "$need"; exit 28; }
    cp -a /from/. /to/
    """;

  private const string CheckScript = """
    list() { cd "$1"; find . -type f -printf '%s %P\n' | sort; }
    list /from > /tmp/from
    list /to > /tmp/to
    [ "$(comm -23 /tmp/from /tmp/to | wc -l)" = 0 ] || { comm -23 /tmp/from /tmp/to | wc -l; exit 3; }
    """;

  /// <summary>
  /// Copies all files into the new folder.
  /// </summary>
  public async Task Copy(string from, string to, string owner, CancellationToken cancellationToken)
  {
    var result = await Run(from, to, CopyScript, owner, cancellationToken);
    if (result.ExitCode == 28)
    {
      throw new InstallerException("records.space", result.Output.Trim());
    }

    Check(result);
  }

  /// <summary>
  /// Checks that the new folder contains all files with the same size.
  /// </summary>
  public async Task Verify(string from, string to, CancellationToken cancellationToken)
  {
    var result = await Run(from, to, CheckScript, string.Empty, cancellationToken);
    if (result.ExitCode == 3)
    {
      throw new InstallerException("records.missing", result.Output.Trim(), to);
    }

    Check(result);
  }

  private static void Check(CommandResult result)
  {
    if (result.ExitCode != 0)
    {
      throw new InstallerException("error.command", result.Error.Trim());
    }
  }

  // The new folder can be on a disk, which is not available to the tool. Docker creates it, if it is missing.
  private Task<CommandResult> Run(string from, string to, string script, string argument, CancellationToken cancellationToken) =>
    docker.Try(["run", "--rm", "--network", "none", "-v", $"{from}:/from:ro", "-v", $"{to}:/to", "--entrypoint", "sh", options.Image, "-c", script.ReplaceLineEndings("\n"), "sh", argument], cancellationToken: cancellationToken);
}
