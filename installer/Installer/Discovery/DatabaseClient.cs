using System.Text;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;
using Mml.Installer.Operations;

namespace Mml.Installer.Discovery;

/// <summary>
/// Works with the databases inside the database container. The root password never leaves the container.
/// </summary>
public sealed partial class DatabaseClient(DockerClient docker)
{
  private const string Helper = "mml_installer";
  private static readonly string[] DropHelper = [$"DROP ROLE IF EXISTS \"{Helper}\";"];
  private const string Login = "export PGPASSWORD=\"$(cat \"$POSTGRES_PASSWORD_FILE\")\"; user=\"$(cat \"$POSTGRES_USER_FILE\")\"; ";

  /// <summary>
  /// Returns name and user of the database of an application.
  /// </summary>
  public static (string Name, string User) Of(Installation installation, string service)
  {
    var connection = string.Empty;
    if (installation.Manageable)
    {
      connection = installation.ReadAppSettings(service).Get($"ConnectionStrings:{(service == "identity" ? "IdentityConnection" : "MediaConnection")}") ?? string.Empty;
    }

    return (Checked(Part(connection, "Database") ?? service), Checked(Part(connection, "User Id") ?? Part(connection, "Username") ?? service));
  }

  /// <summary>
  /// Waits until the database accepts connections.
  /// </summary>
  public async Task Wait(CancellationToken cancellationToken)
  {
    for (var attempt = 0; attempt < 90; attempt++)
    {
      if ((await docker.Try(["exec", Services.Containers["db"], "pg_isready", "-q", "-h", "127.0.0.1", "-U", "postgres"], cancellationToken: cancellationToken)).ExitCode == 0)
      {
        return;
      }

      await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }

    throw new InstallerException("error.databaseNotReady");
  }

  /// <summary>
  /// Writes a dump of a database.
  /// </summary>
  public Task Dump(string database, Stream output, CancellationToken cancellationToken) =>
    Script("exec pg_dump -U \"$user\" -Fc -d \"$1\"", [database], null, output, cancellationToken);

  /// <summary>
  /// Checks that a dump is readable.
  /// </summary>
  public Task Verify(Stream dump, CancellationToken cancellationToken) => Script("exec pg_restore --list > /dev/null", [], dump, null, cancellationToken);

  /// <summary>
  /// Replaces a database with a dump.
  /// </summary>
  public async Task Restore(string database, string owner, Stream dump, CancellationToken cancellationToken)
  {
    await Execute("postgres", $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE);\nCREATE DATABASE \"{database}\" OWNER \"{owner}\";", null, cancellationToken);
    await Script("exec pg_restore -U \"$user\" --exit-on-error -d \"$1\"", [database], dump, null, cancellationToken);
  }

  /// <summary>
  /// Executes statements as root user.
  /// </summary>
  public async Task<string> Execute(string database, string sql, Stream? output, CancellationToken cancellationToken)
  {
    using var input = new MemoryStream(Encoding.UTF8.GetBytes(sql));
    return await Script("exec psql -X -q -A -t -v ON_ERROR_STOP=1 -U \"$user\" -d \"$1\"", [database], input, output, cancellationToken);
  }

  /// <summary>
  /// Changes names and passwords of the root user and the users of the applications. It can be repeated after an interruption.
  /// </summary>
  /// <param name="candidates">The accounts, one of which may be the current root user.</param>
  /// <param name="root">The new root user.</param>
  /// <param name="users">The new users with all names they may have now.</param>
  /// <param name="cancellationToken">Cancels the change.</param>
  public async Task SetAccounts(IReadOnlyList<Account> candidates, Account root, IReadOnlyList<(Account Account, IReadOnlyList<string> Names)> users, CancellationToken cancellationToken)
  {
    var (login, error) = (default(Account), string.Empty);
    foreach (var candidate in candidates)
    {
      var result = await As(candidate, "SELECT 1;", cancellationToken);
      if (result.ExitCode == 0)
      {
        login = candidate;
        break;
      }

      error = result.Error.Trim();
    }

    if (login is null)
    {
      throw new InstallerException("error.command", error);
    }

    if (login.User != root.User)
    {
      // Nobody can rename the user of the own connection.
      var helper = new Account(Helper, CredentialStore.Generate());
      await Change(login, [.. DropHelper, $"CREATE ROLE \"{Helper}\" SUPERUSER LOGIN PASSWORD {Quote(helper.Password)};"], cancellationToken);
      await Change(helper, [Rename(login.User, root.User), Password(root)], cancellationToken);
      login = root;
    }

    await Change(login, [.. DropHelper, Password(root), .. users.SelectMany(user => user.Names.Where(name => name != user.Account.User).Select(name => Rename(name, user.Account.User)).Append(Password(user.Account)))], cancellationToken);
  }

  private async Task Change(Account login, IEnumerable<string> statements, CancellationToken cancellationToken)
  {
    var result = await As(login, string.Join('\n', statements), cancellationToken);
    if (result.ExitCode != 0)
    {
      throw new InstallerException("error.command", result.Error.Trim());
    }
  }

  private async Task<CommandResult> As(Account login, string sql, CancellationToken cancellationToken)
  {
    // The first line is the password, so it is not visible as argument.
    using var input = new MemoryStream(Encoding.UTF8.GetBytes($"{login.Password}\n{sql}\n"));
    const string script = "IFS= read -r PGPASSWORD; export PGPASSWORD; exec psql -X -q -1 -v ON_ERROR_STOP=1 -U \"$1\" -d postgres";
    return await docker.Try(["exec", "-i", Services.Containers["db"], "sh", "-c", script, "sh", Checked(login.User)], input, cancellationToken: cancellationToken);
  }

  private static string Rename(string from, string to) =>
    $"SELECT 'ALTER ROLE \"{Checked(from)}\" RENAME TO \"{Checked(to)}\"' WHERE EXISTS (SELECT FROM pg_roles WHERE rolname = '{from}') AND NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '{to}') \\gexec";

  private static string Password(Account account) => $"ALTER ROLE \"{Checked(account.User)}\" PASSWORD {Quote(account.Password)};";

  private Task<string> Script(string script, IEnumerable<string> arguments, Stream? input, Stream? output, CancellationToken cancellationToken) =>
    docker.Run(["exec", "-i", Services.Containers["db"], "sh", "-c", Login + script, "sh", .. arguments], input, output, cancellationToken);

  private static string? Part(string connection, string name) => Regex.Match(connection, $@"(?:^|;)\s*{name}\s*=\s*([^;]+)", RegexOptions.IgnoreCase) is { Success: true } match ? match.Groups[1].Value.Trim() : null;

  private static string Quote(string value) => $"'{value.Replace("'", "''")}'";

  private static string Checked(string name) => Name().IsMatch(name) ? name : throw new InstallerException("error.databaseName", name);

  [GeneratedRegex(@"^[A-Za-z0-9_\-]+$")]
  private static partial Regex Name();
}
