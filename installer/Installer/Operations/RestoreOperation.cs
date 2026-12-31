using Mml.Installer.Commands;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Restores a backup, also after a failed operation.
/// </summary>
public sealed class RestoreOperation(BackupStore backups, CredentialStore credentials, DockerClient docker, DatabaseClient database, HealthCheck health, InstallationFinder finder) : IOperation
{
  /// <inheritdoc/>
  public string Kind => "restore";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    var backup = BackupStore.Get(installation, request.Name);
    var undone = request.Answers.GetValueOrDefault("postgres");
    if (undone is null && backup.Dumps.Count > 0 && backup.PostgresMajor != installation.PostgresMajor && installation.PostgresMajor is not null)
    {
      throw new InstallerException("error.backupPostgres", backup.PostgresMajor ?? 0, installation.PostgresMajor);
    }

    string[] applications = [Services.Containers["proxy"], Services.Containers["media"], Services.Containers["identity"]];
    List<PlannedStep> steps = [new PlannedStep("verify", context.Text("restore.verify"), token => BackupStore.Check(installation, backup, token))];
    if (request.Answers.GetValueOrDefault("rollback") != "true")
    {
      steps.Add(new PlannedStep("backup", context.Text("restore.backup"), async token => context.Backup = await backups.Create(installation, backup.Dumps.Count > 0, context.Log, token)));
    }

    steps.Add(new PlannedStep("stop", context.Text("update.stop"), token =>
    {
      if (backup.Configuration && backup.Folder == installation.Folder)
      {
        BackupStore.RestoreOverrides(installation, backup);
      }

      return docker.Compose(context.Manageable, ["stop", .. applications], token);
    }));
    if (undone is not null)
    {
      steps.Add(new PlannedStep("data", context.Text("restore.data"), async token =>
      {
        await docker.Compose(context.Manageable, ["stop", Services.Containers["db"]], token);
        SwapData(installation.PathOf("PGDATA_VOL"), undone);
      }));
    }

    if (backup.Configuration)
    {
      if (undone is null)
      {
        steps.Add(new PlannedStep("passwords", context.Text("restore.passwords"), token => RestorePasswords(installation, backup, token)));
      }

      steps.Add(new PlannedStep("files", context.Text("restore.files"), async token =>
      {
        await backups.RestoreFiles(installation, backup, token);
        installation.Forget();
        CredentialStore.ClearPending(installation);
        context.Installation = await finder.Find(token);
      }));
    }

    if (backup.Dumps.Count > 0 && undone is null)
    {
      steps.Add(new PlannedStep("databases", context.Text("restore.databases"), async token =>
      {
        await docker.Compose(context.Manageable, ["up", "-d", Services.Containers["db"]], token);
        await database.Wait(token);
        await backups.RestoreDatabases(context.Manageable, backup, context.Log, token);
      }));
    }

    steps.Add(new PlannedStep("start", context.Text("step.start"), token => Start(context.Manageable, applications, token)));
    steps.Add(new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token)));
    return Task.FromResult(new OperationPlan { Notes = [new Note(context.Text(backup.Dumps.Count > 0 ? "restore.warning" : "restore.warningConfiguration", backup.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm")))], Steps = steps });
  }

  private async Task RestorePasswords(Installation installation, BackupInfo backup, CancellationToken cancellationToken)
  {
    var wanted = BackupStore.Credentials(installation, backup);
    var current = CredentialStore.TryRead(installation);
    var pending = CredentialStore.Pending(installation);
    if (pending is null && current?.SameAccounts(wanted) == true)
    {
      return;
    }

    await docker.Compose(installation, ["up", "-d", "--no-deps", "--no-recreate", Services.Containers["db"], Services.Containers["mbus"]], cancellationToken);
    await database.Wait(cancellationToken);
    await credentials.ChangeAccounts(wanted, [current, pending], cancellationToken);
  }

  private static void SwapData(string data, string major)
  {
    var old = $"{data}-pg{int.Parse(major)}";
    if (!Path.Exists(old))
    {
      return;
    }

    if (Path.Exists(data))
    {
      Directory.Move(data, $"{data}-failed-{DateTime.UtcNow:yyyyMMddHHmmss}");
    }

    Directory.Move(old, data);
  }

  private async Task Start(Installation installation, string[] applications, CancellationToken cancellationToken)
  {
    await docker.Compose(installation, ["up", "-d", "--remove-orphans"], cancellationToken);
    await docker.Compose(installation, ["up", "-d", "--no-deps", "--force-recreate", Services.Containers["cache"], .. applications], cancellationToken);
  }
}
