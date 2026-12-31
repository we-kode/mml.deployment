using Mml.Installer.Commands;

namespace Mml.Installer.Configuration;

/// <summary>
/// Creates files and folders of the server with the rights of the services.
/// </summary>
public sealed class HostFiles(ICommandRunner commands, InstallerOptions options)
{
  /// <summary>
  /// Whether the path is available to the tool.
  /// </summary>
  public bool IsMounted(string path) => options.Mounts.Any(mount => path == mount || path.StartsWith(mount.TrimEnd('/', '\\') + Path.DirectorySeparatorChar));

  /// <summary>
  /// Creates a folder and sets its owner and mode.
  /// </summary>
  public async Task CreateFolder(string path, string owner, string mode, CancellationToken cancellationToken)
  {
    if (IsMounted(path))
    {
      Directory.CreateDirectory(path);
      await Own(path, owner, mode, false, cancellationToken);
      return;
    }

    // Docker creates a missing folder of the server, when it is mounted.
    await Execute("docker", ["run", "--rm", "--network", "none", "-v", $"{path}:/target", "--entrypoint", "sh", options.Image, "-c", "chown \"$1\" /target && chmod \"$2\" /target", "sh", owner, mode], cancellationToken);
  }

  /// <summary>
  /// Writes a file and sets its owner and mode.
  /// </summary>
  public async Task Write(string path, string content, string owner, string mode, CancellationToken cancellationToken)
  {
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    if (!File.Exists(path) && !OperatingSystem.IsWindows())
    {
      // The file is never readable by others, not even until its mode is set.
      await using var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
    }

    await File.WriteAllTextAsync(path, content, cancellationToken);
    await Own(path, owner, mode, false, cancellationToken);
  }

  /// <summary>
  /// Sets owner and mode of a file or folder.
  /// </summary>
  public async Task Own(string path, string owner, string mode, bool recursive, CancellationToken cancellationToken)
  {
    if (OperatingSystem.IsWindows())
    {
      return;
    }

    await Execute("chown", recursive ? ["-R", owner, "--", path] : [owner, "--", path], cancellationToken);
    if (mode.Length > 0)
    {
      await Execute("chmod", [mode, "--", path], cancellationToken);
    }
  }

  /// <summary>
  /// Copies files with their full path, owner and mode.
  /// </summary>
  public Task CopyTo(string folder, IEnumerable<string> paths, CancellationToken cancellationToken) => Execute("cp", ["-a", "--parents", "-t", folder, "--", .. paths], cancellationToken);

  /// <summary>
  /// Copies files back to the path they were copied from.
  /// </summary>
  public Task CopyBack(string folder, CancellationToken cancellationToken) => Execute("cp", ["-a", "--", $"{folder}/.", "/"], cancellationToken);

  /// <summary>
  /// Returns the difference of two texts.
  /// </summary>
  public async Task<string> Difference(string currentPath, string newContent, CancellationToken cancellationToken)
  {
    using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(newContent));
    var result = await commands.Run("diff", ["-u", "--strip-trailing-cr", "--label", "current", "--label", "new", currentPath, "-"], input, cancellationToken: cancellationToken);
    return result.Output;
  }

  private async Task Execute(string file, IEnumerable<string> arguments, CancellationToken cancellationToken)
  {
    var result = await commands.Run(file, arguments, cancellationToken: cancellationToken);
    if (result.ExitCode != 0)
    {
      throw new InstallerException("error.command", result.Error.Trim());
    }
  }
}
