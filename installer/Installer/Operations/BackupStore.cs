using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Creates and restores backups of databases, configuration and keys.
/// </summary>
public sealed partial class BackupStore(DatabaseClient database, DockerClient docker, HostFiles files)
{
  private const string InfoFile = "backup.json";
  private static readonly string[] Folders = ["SECRETS_VOL", "DB_CONFIG_VOL", "IDENTITY_SECRETS_PATH"];
  private static readonly string[] Files = ["PG_CONFIG_VOL", "ENABLED_PLUGINS_FILE", "CONFIG_FILE", "IDENTITY_APPSETTINGS", "MEDIA_APPSETTINGS", "ENCRYPT_SECRET_FILE", "SIGN_SECRET_FILE", "FEDERATION_KEY_SECRET_FILE", "LIVESTREAM_KEY_SECRET_FILE"];

  /// <summary>
  /// Returns all complete backups, the newest first.
  /// </summary>
  public static IReadOnlyList<BackupInfo> List(Installation installation) => !Directory.Exists(installation.BackupFolder) ? [] :
    [.. Directory.GetDirectories(installation.BackupFolder).Select(folder => Path.Combine(folder, InfoFile)).Where(File.Exists)
      .Select(file => JsonSerializer.Deserialize<BackupInfo>(File.ReadAllText(file), Catalog.Json)!).OrderByDescending(backup => backup.Created)];

  /// <summary>
  /// Returns a backup.
  /// </summary>
  public static BackupInfo Get(Installation installation, string name) => List(installation).FirstOrDefault(backup => backup.Name == name) ?? throw new InstallerException("error.backupMissing", name);

  /// <summary>
  /// Creates a backup and returns its name.
  /// </summary>
  public async Task<string> Create(Installation installation, bool withDatabases, Action<string> log, CancellationToken cancellationToken)
  {
    var created = DateTime.UtcNow;
    var name = $"{created:yyyy-MM-dd-HHmmss}{(withDatabases ? string.Empty : "-config")}";
    var folder = Path.Combine(installation.BackupFolder, $"{name}.partial");
    await files.CreateFolder(installation.BackupFolder, "0:0", "700", cancellationToken);
    await files.CreateFolder(folder, "0:0", "700", cancellationToken);
    var dumps = new Dictionary<string, string>();
    if (withDatabases)
    {
      if (installation.Manageable)
      {
        await docker.Compose(installation, ["up", "-d", "--no-deps", "--no-recreate", Services.Containers["db"]], cancellationToken);
      }

      await database.Wait(cancellationToken);
      foreach (var service in Services.Applications)
      {
        var (source, _) = DatabaseClient.Of(installation, service);
        await CheckSpace(installation, source, cancellationToken);
        log(source);
        dumps[service] = await Dump(source, Path.Combine(folder, $"{service}.dump"), cancellationToken);
      }
    }

    if (installation.Manageable)
    {
      var target = Path.Combine(folder, "files");
      Directory.CreateDirectory(target);
      await files.CopyTo(target, Paths(installation), cancellationToken);
    }

    var info = new BackupInfo(name, created, installation.VersionOf("identity")?.ToString(), installation.VersionOf("media")?.ToString(), installation.PostgresMajor, installation.Folder, dumps, installation.Manageable);
    await File.WriteAllTextAsync(Path.Combine(folder, InfoFile), JsonSerializer.Serialize(info, Catalog.Json), cancellationToken);
    Directory.Move(folder, Path.Combine(installation.BackupFolder, name));
    return name;
  }

  /// <summary>
  /// Checks that the dumps of a backup are unchanged.
  /// </summary>
  public static async Task Check(Installation installation, BackupInfo backup, CancellationToken cancellationToken)
  {
    foreach (var (service, hash) in backup.Dumps)
    {
      await using var dump = File.OpenRead(DumpPath(installation, backup, service));
      if (Convert.ToHexString(await SHA256.HashDataAsync(dump, cancellationToken)) != hash)
      {
        throw new InstallerException("error.backupDamaged", backup.Name);
      }
    }
  }

  /// <summary>
  /// Reads the passwords stored in a backup.
  /// </summary>
  public static Credentials Credentials(Installation installation, BackupInfo backup)
  {
    var files = Path.Combine(installation.BackupFolder, backup.Name, "files");
    var env = EnvFile.Parse(File.ReadAllText(files + installation.EnvPath));
    return CredentialStore.Read(new Installation { Folder = installation.Folder, EnvPath = installation.EnvPath, Env = env, Manageable = true }, files);
  }

  /// <summary>
  /// Restores the configuration.
  /// </summary>
  public Task RestoreFiles(Installation installation, BackupInfo backup, CancellationToken cancellationToken) =>
    backup.Folder == installation.Folder ? files.CopyBack(Path.Combine(installation.BackupFolder, backup.Name, "files"), cancellationToken) : throw new InstallerException("error.backupFolder", backup.Folder);

  /// <summary>
  /// Restores or removes the compose files of the admin. A mistake in them would prevent every other step.
  /// </summary>
  public static void RestoreOverrides(Installation installation, BackupInfo backup)
  {
    foreach (var file in Directory.GetFiles(installation.Folder, "*compose.override.y*ml"))
    {
      var stored = Path.Combine(installation.BackupFolder, backup.Name, "files") + file;
      if (File.Exists(stored))
      {
        File.Copy(stored, file, true);
      }
      else
      {
        File.Delete(file);
      }
    }
  }

  /// <summary>
  /// Restores the databases.
  /// </summary>
  public async Task RestoreDatabases(Installation installation, BackupInfo backup, Action<string> log, CancellationToken cancellationToken)
  {
    foreach (var service in backup.Dumps.Keys)
    {
      var (name, user) = DatabaseClient.Of(installation, service);
      log(name);
      await using var dump = File.OpenRead(DumpPath(installation, backup, service));
      await database.Restore(name, user, dump, cancellationToken);
    }
  }

  private async Task<string> Dump(string source, string path, CancellationToken cancellationToken)
  {
    await using (var output = File.Create(path))
    {
      await database.Dump(source, output, cancellationToken);
    }

    await using (var dump = File.OpenRead(path))
    {
      await database.Verify(dump, cancellationToken);
    }

    await using var content = File.OpenRead(path);
    return Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken));
  }

  private async Task CheckSpace(Installation installation, string source, CancellationToken cancellationToken)
  {
    var size = await database.Execute(source, "SELECT pg_database_size(current_database());", null, cancellationToken);
    if (long.TryParse(size.Trim(), out var bytes) && new DriveInfo(installation.BackupFolder).AvailableFreeSpace < bytes)
    {
      throw new InstallerException("error.space", bytes / 1_000_000 + 1);
    }
  }

  private static IEnumerable<string> Paths(Installation installation)
  {
    string? Configured(string key, string fallback = "") => installation.Env.Get(key) is { Length: > 0 } || fallback.Length > 0 ? installation.PathOf(key, fallback) : null;
    var proxy = Configured("CONF_TEMPLATE");
    List<string?> paths =
    [
      installation.EnvPath,
      .. Directory.GetFiles(installation.Folder, "*compose*.y*ml"),
      .. installation.ComposeFiles,
      .. Folders.Select(key => Configured(key)),
      .. Files.Select(key => Configured(key)),
      Configured("MEDIA_SECRETS_PATH", "./media/secrets"),
      Configured("LIVESTREAM_KEY_PATH", "./media/livestream-key"),
      Configured("MEDIA_STYLING", "./media/styling.json"),
      Configured("MEDIAMTX_CONFIG", "./mediamtx/mediamtx.yml"),
      Path.Combine(installation.Folder, "db", "initdb.d"),
      Configured("CONFIG_PATH") is { } cache ? Path.Combine(cache, "redis.conf") : null,
      // Without certificates of the system, which may be used as folder of the certificates.
      Configured("VOL_CERTS") is { } certificates && !certificates.StartsWith("/etc/") ? certificates : null,
      .. proxy is null ? [] : new[] { "default.conf.template", "15-mml-listen.sh", "staticfiles" }.Select(name => Path.Combine(proxy, name))
    ];
    return paths.OfType<string>().Distinct().Where(Path.Exists);
  }

  private static string DumpPath(Installation installation, BackupInfo backup, string service) =>
    BackupName().IsMatch(backup.Name) && Services.Applications.Contains(service) ? Path.Combine(installation.BackupFolder, backup.Name, $"{service}.dump") : throw new InstallerException("error.backupMissing", backup.Name);

  [GeneratedRegex(@"^[0-9\-]+(-config)?$")]
  private static partial Regex BackupName();
}
