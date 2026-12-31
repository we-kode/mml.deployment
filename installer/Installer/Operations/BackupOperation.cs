using Mml.Installer.Data;

namespace Mml.Installer.Operations;

/// <summary>
/// Creates a backup.
/// </summary>
public sealed class BackupOperation(BackupStore backups) : IOperation
{
  /// <inheritdoc/>
  public string Kind => "backup";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Installation ?? throw new InstallerException("error.notInstalled");
    List<Note> notes = [new Note(context.Text("backup.records")), new Note(context.Text("backup.keys"), "setup/backend/media#livestreams")];
    if (!installation.Manageable)
    {
      notes.Add(new Note(context.Text("backup.databasesOnly")));
    }

    return Task.FromResult(new OperationPlan
    {
      Notes = notes,
      Steps =
      [
        new PlannedStep("backup", context.Text("step.backup"), async token =>
        {
          var name = await backups.Create(installation, true, context.Log, token);
          context.Results.Add(new ResultValue(context.Text("backup.folder"), Path.Combine(installation.BackupFolder, name)));
        })
      ]
    });
  }
}
