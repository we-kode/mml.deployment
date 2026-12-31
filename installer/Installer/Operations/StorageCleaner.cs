using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Finds and removes backups, exports, old data, logs and images, which are not needed anymore.
/// </summary>
public sealed partial class StorageCleaner(DockerClient docker)
{
  /// <summary>
  /// Returns everything, which can be removed.
  /// </summary>
  /// <param name="installation">The installation.</param>
  /// <param name="journal">The unfinished operation, whose backup is still needed.</param>
  /// <param name="cancellationToken">Cancels the search.</param>
  public async Task<IReadOnlyList<StoredItem>> List(Installation installation, Journal? journal, CancellationToken cancellationToken)
  {
    var items = Paths(installation).Where(entry => journal is null || (entry.Kind == "export" || (entry.Kind == "backup" && Path.GetFileName(entry.Path) != journal.Backup)))
      .Select(entry => new StoredItem($"{entry.Kind}:{Path.GetFileName(entry.Path)}", entry.Kind, Path.GetFileName(entry.Path), Size(entry.Path), Directory.Exists(entry.Path) ? Directory.GetLastWriteTimeUtc(entry.Path) : File.GetLastWriteTimeUtc(entry.Path))).ToList();
    if (journal is null)
    {
      items.AddRange(await Images(installation, cancellationToken));
    }

    return [.. items.OrderBy(item => item.Kind).ThenByDescending(item => item.Created)];
  }

  /// <summary>
  /// Removes entries by their id. Unknown ids are ignored, so no path can be entered.
  /// </summary>
  public async Task Remove(Installation installation, Journal? journal, IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
  {
    var paths = Paths(installation).ToLookup(entry => $"{entry.Kind}:{Path.GetFileName(entry.Path)}", entry => entry.Path);
    foreach (var item in (await List(installation, journal, cancellationToken)).Where(item => ids.Contains(item.Id)))
    {
      if (item.Kind == "image")
      {
        await docker.Run(["rmi", item.Name], cancellationToken: cancellationToken);
        continue;
      }

      foreach (var path in paths[item.Id])
      {
        if (item.Kind == "log")
        {
          // The reverse proxy keeps the file open, so it is only emptied.
          await using var file = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite);
        }
        else if (Directory.Exists(path))
        {
          Directory.Delete(path, true);
        }
        else
        {
          File.Delete(path);
        }
      }
    }
  }

  /// <summary>
  /// Writes a backup as zip archive.
  /// </summary>
  public static async Task Archive(Installation installation, BackupInfo backup, Stream output, CancellationToken cancellationToken)
  {
    var folder = Path.Combine(installation.BackupFolder, backup.Name);
    await using var archive = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, true, null, cancellationToken);
    foreach (var file in Files(folder))
    {
      // The dumps are already compressed.
      var level = file.Extension == ".dump" ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
      await archive.CreateEntryFromFileAsync(file.FullName, $"{backup.Name}/{Path.GetRelativePath(folder, file.FullName).Replace('\\', '/')}", level, cancellationToken);
    }
  }

  private static IEnumerable<(string Kind, string Path)> Paths(Installation installation)
  {
    foreach (var folder in Entries(installation.BackupFolder))
    {
      yield return (folder.EndsWith(".partial") ? "temporary" : "backup", folder);
    }

    foreach (var file in Entries(installation.ExportFolder))
    {
      yield return ("export", file);
    }

    if (!installation.Manageable)
    {
      yield break;
    }

    var data = installation.PathOf("PGDATA_VOL");
    foreach (var folder in Entries(Path.GetDirectoryName(data)!).Where(folder => folder.StartsWith(data) && OldData().IsMatch(folder[data.Length..])))
    {
      yield return ("data", folder);
    }

    foreach (var file in Entries(installation.PathOf("PROXY_LOGS", "./reverse-proxy/logs")).Where(file => LogFile().IsMatch(Path.GetFileName(file)) && new FileInfo(file).Length > 0))
    {
      yield return ("log", file);
    }
  }

  private async Task<IEnumerable<StoredItem>> Images(Installation installation, CancellationToken cancellationToken)
  {
    // Only images of MML, other programs on this server may use the rest.
    var output = await docker.Try(["images", "--format", "{{.Repository}}:{{.Tag}}\t{{.Size}}\t{{.CreatedAt}}", "--filter", "reference=w3kod3/wekode.mml.*"], cancellationToken: cancellationToken);
    var used = (await docker.Try(["ps", "-a", "--format", "{{.Image}}"], cancellationToken: cancellationToken)).Output.Split('\n', StringSplitOptions.TrimEntries).ToHashSet();
    return output.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t'))
      .Where(parts => parts.Length == 3 && !used.Contains(parts[0]) && Services.Applications.Any(service => parts[0].StartsWith($"{Services.ApplicationImage(service, string.Empty)}")) && !parts[0].EndsWith(":<none>"))
      .Where(parts => Services.Applications.All(service => parts[0] != Services.ApplicationImage(service, installation.VersionOf(service)?.ToString() ?? string.Empty)))
      .Select(parts => new StoredItem($"image:{parts[0]}", "image", parts[0], Bytes(parts[1]), DateTime.TryParse(parts[2].Split(" +")[0].Split(" -")[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var created) ? created : default));
  }

  private static long Bytes(string size)
  {
    var match = Measure().Match(size);
    var factor = match.Groups[2].Value switch { "GB" => 1e9, "MB" => 1e6, "kB" => 1e3, _ => 1 };
    return match.Success ? (long)(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * factor) : 0;
  }

  private static string[] Entries(string folder) => Directory.Exists(folder) ? Directory.GetFileSystemEntries(folder) : [];

  private static long Size(string path) => Directory.Exists(path) ? Files(path).Sum(file => file.Length) : new FileInfo(path).Length;

  private static IEnumerable<FileInfo> Files(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true });

  [GeneratedRegex(@"^-(pg\d+|failed-\d+)$")]
  private static partial Regex OldData();

  [GeneratedRegex(@"\.log(\.|$)")]
  private static partial Regex LogFile();

  [GeneratedRegex(@"^([\d.]+)\s*([A-Za-z]+)$")]
  private static partial Regex Measure();
}
