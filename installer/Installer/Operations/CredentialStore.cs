using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Reads and changes the passwords of the services in their configuration, the database and the message bus.
/// </summary>
public sealed partial class CredentialStore(DockerClient docker, DatabaseClient database, HostFiles files)
{
  /// <summary>
  /// Creates a random password.
  /// </summary>
  public static string Generate() => RandomNumberGenerator.GetHexString(48, true);

  /// <summary>
  /// Reads the passwords of the configuration.
  /// </summary>
  /// <param name="installation">The installation.</param>
  /// <param name="root">The folder the files are stored below, e.g. in a backup.</param>
  public static Credentials Read(Installation installation, string root = "")
  {
    var settings = Services.Applications.ToDictionary(service => service, service => JsonSettings.Parse(File.ReadAllText(root + installation.AppSettings(service))));
    var databases = new Dictionary<string, Account>();
    var messageBus = new Dictionary<string, Account>();
    foreach (var (service, values) in settings)
    {
      var connection = new DbConnectionStringBuilder { ConnectionString = values.Get(ConnectionKey(service)) ?? string.Empty };
      databases[service] = new Account(Value(connection, "User Id", "Username", "User") ?? service, Value(connection, "Password", "Pwd") ?? throw new InstallerException("error.password", ConnectionKey(service)));
      messageBus[service] = new Account(values.Get("MessageBus:User") ?? throw new InstallerException("error.password", "MessageBus:User"), values.Get("MessageBus:Password") ?? string.Empty);
    }

    return new Credentials
    {
      Root = new Account(File.ReadAllText(root + RootFile(installation, "POSTGRES_USER_FILE")).TrimEnd('\r', '\n'), File.ReadAllText(root + RootFile(installation, "POSTGRES_PASSWORD_FILE")).TrimEnd('\r', '\n')),
      Databases = databases,
      Cache = CachePassword().Match(settings["identity"].Get("ConnectionStrings:DistributedCache") ?? string.Empty).Groups[2].Value,
      MessageBus = messageBus
    };
  }

  /// <summary>
  /// Reads the passwords or returns null, if the configuration is damaged.
  /// </summary>
  public static Credentials? TryRead(Installation installation)
  {
    try
    {
      return Read(installation);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InstallerException or JsonException or ArgumentException)
    {
      return null;
    }
  }

  /// <summary>
  /// Returns the new passwords of an unfinished change.
  /// </summary>
  public static Credentials? Pending(Installation installation) => File.Exists(PendingPath(installation)) ? JsonSerializer.Deserialize<Credentials>(File.ReadAllText(PendingPath(installation))) : null;

  /// <summary>
  /// Stores the new passwords until the change is finished.
  /// </summary>
  public Task SavePending(Installation installation, Credentials credentials, CancellationToken cancellationToken) =>
    files.Write(PendingPath(installation), JsonSerializer.Serialize(credentials), "0:0", "600", cancellationToken);

  /// <summary>
  /// Removes the stored new passwords.
  /// </summary>
  public static void ClearPending(Installation installation) => File.Delete(PendingPath(installation));

  /// <summary>
  /// Changes the passwords in the database and the message bus.
  /// </summary>
  /// <param name="wanted">The new passwords.</param>
  /// <param name="known">All passwords, one of which may be the current one of the root user.</param>
  /// <param name="cancellationToken">Cancels the change.</param>
  public async Task ChangeAccounts(Credentials wanted, IEnumerable<Credentials?> known, CancellationToken cancellationToken)
  {
    var all = known.Append(wanted).OfType<Credentials>().ToList();
    var users = wanted.Databases.Select(entry => (entry.Value, (IReadOnlyList<string>)[.. all.Select(credentials => credentials.Databases[entry.Key].User).Distinct()])).ToList();
    await database.SetAccounts([.. all.Select(credentials => credentials.Root).Distinct()], wanted.Root, users, cancellationToken);
    var accounts = wanted.MessageBus.Values.Distinct().ToList();
    foreach (var account in accounts)
    {
      await ChangeMessageBus(account, cancellationToken);
    }

    foreach (var user in all.SelectMany(credentials => credentials.MessageBus.Values).Select(account => account.User).Distinct().Except(accounts.Select(account => account.User)))
    {
      // The user may already be removed, if the change was interrupted.
      await docker.Try(["exec", Services.Containers["mbus"], "rabbitmqctl", "-q", "delete_user", "--", user], cancellationToken: cancellationToken);
    }
  }

  /// <summary>
  /// Writes changed passwords to the configuration.
  /// </summary>
  public async Task Write(Installation installation, Credentials wanted, CancellationToken cancellationToken)
  {
    foreach (var service in Services.Applications)
    {
      var settings = installation.ReadAppSettings(service);
      var connection = settings.Get(ConnectionKey(service)) ?? string.Empty;
      settings.Set(ConnectionKey(service), DatabaseUser().Replace(DatabasePassword().Replace(connection, match => match.Groups[1].Value + wanted.Databases[service].Password), match => match.Groups[1].Value + wanted.Databases[service].User));
      settings.Set("MessageBus:User", wanted.MessageBus[service].User);
      settings.Set("MessageBus:Password", wanted.MessageBus[service].Password);
      if (service == "identity")
      {
        var cache = settings.Get("ConnectionStrings:DistributedCache") ?? string.Empty;
        settings.Set("ConnectionStrings:DistributedCache", CachePassword().Replace(cache, match => match.Groups[1].Value + wanted.Cache));
      }

      await File.WriteAllTextAsync(installation.AppSettings(service), settings.ToString(), cancellationToken);
      var initial = Path.Combine(installation.PathOf("DB_CONFIG_VOL"), $"{service}.conf");
      await Replace(initial, InitialPassword(), wanted.Databases[service].Password, cancellationToken);
      await Replace(initial, InitialUser(), wanted.Databases[service].User, cancellationToken);
    }

    await File.WriteAllTextAsync(RootFile(installation, "POSTGRES_USER_FILE"), wanted.Root.User, cancellationToken);
    await File.WriteAllTextAsync(RootFile(installation, "POSTGRES_PASSWORD_FILE"), wanted.Root.Password, cancellationToken);
    await Replace(Path.Combine(installation.PathOf("CONFIG_PATH"), "redis.conf"), RedisPassword(), wanted.Cache, cancellationToken);
    await Replace(installation.PathOf("CONFIG_FILE"), MessageBusPassword(), wanted.MessageBus["identity"].Password, cancellationToken);
    await Replace(installation.PathOf("CONFIG_FILE"), MessageBusUser(), wanted.MessageBus["identity"].User, cancellationToken);
  }

  private async Task ChangeMessageBus(Account account, CancellationToken cancellationToken)
  {
    var attempt = 0;
    while (true)
    {
      var users = await Control(["list_users", "--no-table-headers"], cancellationToken);
      var exists = users.Output.Split('\n').Any(line => line.Split('\t')[0] == account.User);
      // Without the password as argument rabbitmqctl reads it from the input.
      using var input = new MemoryStream(Encoding.UTF8.GetBytes($"{account.Password}\n"));
      var result = users.ExitCode != 0 ? users : await docker.Try(["exec", "-i", Services.Containers["mbus"], "rabbitmqctl", "-q", exists ? "change_password" : "add_user", "--", account.User], input, cancellationToken: cancellationToken);
      if (result.ExitCode == 0)
      {
        result = await Control(["set_user_tags", "--", account.User, "administrator"], cancellationToken);
      }

      if (result.ExitCode == 0)
      {
        result = await Control(["set_permissions", "-p", "/", "--", account.User, ".*", ".*", ".*"], cancellationToken);
      }

      if (result.ExitCode == 0)
      {
        return;
      }

      if (++attempt == 20)
      {
        throw new InstallerException("error.command", result.Error.Trim());
      }

      await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }
  }

  private Task<CommandResult> Control(string[] arguments, CancellationToken cancellationToken) =>
    docker.Try(["exec", Services.Containers["mbus"], "rabbitmqctl", "-q", .. arguments], cancellationToken: cancellationToken);

  private static async Task Replace(string path, Regex pattern, string value, CancellationToken cancellationToken)
  {
    if (File.Exists(path))
    {
      var text = await File.ReadAllTextAsync(path, cancellationToken);
      await File.WriteAllTextAsync(path, pattern.Replace(text, match => match.Groups[1].Value + value), cancellationToken);
    }
  }

  private static string? Value(DbConnectionStringBuilder connection, params string[] keys) => keys.Where(connection.ContainsKey).Select(key => connection[key].ToString()).FirstOrDefault();

  private static string ConnectionKey(string service) => service == "identity" ? "ConnectionStrings:IdentityConnection" : "ConnectionStrings:MediaConnection";

  private static string RootFile(Installation installation, string variable) => Path.Combine(installation.PathOf("SECRETS_VOL"), installation.Env.Get(variable) ?? string.Empty);

  private static string PendingPath(Installation installation) => Path.Combine(installation.StateFolder, "passwords.json");

  [GeneratedRegex("""((?:^|;)\s*(?:Password|Pwd)\s*=\s*)(?:"[^"]*"|'[^']*'|[^;]*)""", RegexOptions.IgnoreCase)]
  private static partial Regex DatabasePassword();

  [GeneratedRegex("""((?:^|;)\s*(?:User Id|Username|User)\s*=\s*)(?:"[^"]*"|'[^']*'|[^;]*)""", RegexOptions.IgnoreCase)]
  private static partial Regex DatabaseUser();

  [GeneratedRegex(@"((?:^|,)\s*password\s*=\s*)([^,]*)", RegexOptions.IgnoreCase)]
  private static partial Regex CachePassword();

  [GeneratedRegex(@"^(\s*(?:IDENTITY|MEDIA)_PW\s*=)[^\r\n]*", RegexOptions.Multiline)]
  private static partial Regex InitialPassword();

  [GeneratedRegex(@"^(\s*(?:IDENTITY|MEDIA)_USR\s*=)[^\r\n]*", RegexOptions.Multiline)]
  private static partial Regex InitialUser();

  [GeneratedRegex(@"^(\s*requirepass\s+)[^\r\n]*", RegexOptions.Multiline)]
  private static partial Regex RedisPassword();

  [GeneratedRegex(@"^(\s*default_pass\s*=\s*)[^\r\n]*", RegexOptions.Multiline)]
  private static partial Regex MessageBusPassword();

  [GeneratedRegex(@"^(\s*default_user\s*=\s*)[^\r\n]*", RegexOptions.Multiline)]
  private static partial Regex MessageBusUser();
}
