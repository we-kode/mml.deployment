using System.IO.Compression;
using Mml.Installer.Commands;
using Mml.Installer.Operations;

namespace Mml.Installer.Test;

public sealed class StorageTests : IDisposable
{
  private readonly TestInstallation installation = new("4.1.0");
  private readonly StorageCleaner cleaner;

  public StorageTests()
  {
    cleaner = new StorageCleaner(new DockerClient(installation.Commands));
    installation.Commands.Answer = command => command.StartsWith("docker images") ? new CommandResult(0, "w3kod3/wekode.mml.identity:4.0.2\t280MB\t2026-01-02 10:00:00 +0100 CET\nw3kod3/wekode.mml.identity:4.1.0\t280MB\t2026-01-02 10:00:00 +0100 CET\nw3kod3/wekode.mml.installer:latest\t1GB\t2026-01-02 10:00:00 +0100 CET\n", string.Empty) : null;
    foreach (var file in new[] { "backups/2026-01-01-100000/backup.json", "backups/2026-01-01-100000/files/etc/x", "backups/2026-01-02-100000.partial/x", "exports/records-1.csv", "db/data-pg16/PG_VERSION", "db/data-old/PG_VERSION", "reverse-proxy/logs/error.log", "reverse-proxy/logs/notes.txt" })
    {
      Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(installation.Folder, file))!);
      File.WriteAllText(Path.Combine(installation.Folder, file), "content");
    }
  }

  public void Dispose() => installation.Dispose();

  [Fact]
  public async Task OnlyUnusedThingsAreListed()
  {
    var ids = (await List()).Select(item => item.Id);
    Assert.Equal(["backup:2026-01-01-100000", "data:data-pg16", "export:records-1.csv", "image:w3kod3/wekode.mml.identity:4.0.2", "log:error.log", "temporary:2026-01-02-100000.partial"], ids.Order());
  }

  [Fact]
  public async Task BackupOfAnUnfinishedOperationIsKept()
  {
    var journal = new Journal { Request = TestInstallation.Request("update"), Backup = "2026-01-01-100000" };
    Assert.Equal(["export:records-1.csv"], (await List(journal)).Select(item => item.Id));
  }

  [Fact]
  public async Task OnlyKnownEntriesAreRemoved()
  {
    await cleaner.Remove((await installation.Context()).Installation!, null, ["backup:2026-01-01-100000", "log:error.log", "export:../.env", "data:data", "backup:..", "data:data-old", "image:w3kod3/wekode.mml.identity:4.0.2"], default);
    Assert.False(Directory.Exists(Path.Combine(installation.Folder, "backups/2026-01-01-100000")));
    Assert.Equal(string.Empty, installation.Read("reverse-proxy/logs/error.log"));
    Assert.True(File.Exists(Path.Combine(installation.Folder, ".env")));
    Assert.True(Directory.Exists(Path.Combine(installation.Folder, "db/data")));
    Assert.True(Directory.Exists(Path.Combine(installation.Folder, "db/data-old")));
    Assert.Contains("docker rmi w3kod3/wekode.mml.identity:4.0.2", installation.Commands.Commands);
  }

  [Fact]
  public async Task BackupIsDownloadedAsZip()
  {
    using var output = new MemoryStream();
    var backup = new BackupInfo("2026-01-01-100000", DateTime.UtcNow, "4.1.0", "4.1.0", 17, installation.Folder, new Dictionary<string, string>(), true);
    await StorageCleaner.Archive((await installation.Context()).Installation!, backup, output, default);
    using var archive = new ZipArchive(output);
    Assert.Equal(["2026-01-01-100000/backup.json", "2026-01-01-100000/files/etc/x"], archive.Entries.Select(entry => entry.FullName).Order());
  }

  private async Task<IReadOnlyList<StoredItem>> List(Journal? journal = null) => await cleaner.List((await installation.Context()).Installation!, journal, default);
}
