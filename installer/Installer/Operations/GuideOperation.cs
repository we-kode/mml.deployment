using Mml.Installer.Data;

namespace Mml.Installer.Operations;

/// <summary>
/// Executes a guided change.
/// </summary>
public sealed class GuideOperation(Catalog catalog, StepExecutor executor, BackupStore backups, HealthCheck health) : IOperation
{
  /// <inheritdoc/>
  public string Kind => "guide";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    var guide = catalog.Guides.FirstOrDefault(guide => guide.Id == request.Name) ?? throw new InstallerException("error.guide", request.Name);
    if (!installation.Supports(guide.From))
    {
      throw new InstallerException("error.needsVersion", guide.From!);
    }

    var answers = Fields.Complete(guide.Questions, new Dictionary<string, string>(), request.Answers);
    return Task.FromResult(new OperationPlan
    {
      Fields = guide.Questions,
      Values = answers,
      Errors = Fields.Validate(guide.Questions, answers, installation, context),
      Notes = [new Note(guide.Text.In(context.Language), guide.Docs), .. StepExecutor.Notes(guide.Steps, context, answers)],
      Steps =
      [
        new PlannedStep("backup", context.Text("step.backupConfiguration"), async token => context.Backup = await backups.Create(installation, false, context.Log, token)),
        .. executor.Plan(guide.Steps, context, answers, guide.Id),
        new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token))
      ]
    });
  }
}
