using Mml.Installer.Data;

namespace Mml.Installer.Operations;

/// <summary>
/// Changes the public pages with the privacy policy and the legal information.
/// </summary>
public sealed class PagesOperation(Catalog catalog, InformationPages pages, BackupStore backups) : IOperation
{
  /// <summary>
  /// The first version with these pages.
  /// </summary>
  public const string From = "4.1.0";

  /// <inheritdoc/>
  public string Kind => "pages";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    if (!installation.Supports(From))
    {
      throw new InstallerException("error.needsVersion", From);
    }

    var folder = Path.Combine(installation.PathOf("CONF_TEMPLATE"), "staticfiles");
    var fields = catalog.Install.Where(field => InformationPages.Names.Contains(field.Key)).ToList();
    var values = InformationPages.Names.ToDictionary(name => name, name => InformationPages.Read(folder, name));
    var answers = Fields.Complete(fields, values, request.Answers);
    var changed = fields.Where(field => answers[field.Key] != values[field.Key] || (context.Resuming && request.Answers.ContainsKey(field.Key))).ToList();
    return Task.FromResult(new OperationPlan
    {
      Fields = fields,
      Values = values,
      Errors = Fields.Validate(fields, answers, installation, context),
      Notes = [new Note(context.Text("pages.note"), "setup/backend/reverse-proxy#privacy-policy-and-legal-information")],
      Steps = changed.Count == 0 ? [] :
      [
        new PlannedStep("backup", context.Text("step.backupConfiguration"), async token => context.Backup = await backups.Create(installation, false, context.Log, token)),
        .. changed.Select(field => new PlannedStep($"page/{field.Key}", context.Text("pages.write", field.Label.In(context.Language)), token => pages.Write(folder, field.Key, field.Label.In(context.Language), context.Language, answers[field.Key], token)))
      ]
    });
  }
}
