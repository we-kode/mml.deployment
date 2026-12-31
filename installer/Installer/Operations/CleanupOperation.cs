using Mml.Installer.Data;

namespace Mml.Installer.Operations;

/// <summary>
/// Removes stored files in the terminal.
/// </summary>
public sealed class CleanupOperation(Catalog catalog, StorageCleaner cleaner) : IOperation
{
  /// <inheritdoc/>
  public string Kind => "cleanup";

  /// <inheritdoc/>
  public async Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Installation ?? throw new InstallerException("error.notInstalled");
    var items = await cleaner.List(installation, null, cancellationToken);
    List<Field> fields = [.. items.Select(item => new Field { Key = item.Id, Group = "files", Type = "bool", Default = "false", Section = catalog.Localized($"stored.{item.Kind}"), Label = new LocalizedText { ["en"] = $"{item.Name} ({item.Bytes / 1e6:0.0} MB)" } })];
    var answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    var selected = items.Where(item => answers[item.Id] == "true").ToList();
    return new OperationPlan
    {
      Fields = fields,
      Values = answers,
      Errors = Fields.Validate(fields, answers, installation, context),
      Steps = [.. selected.Select(item => new PlannedStep(item.Id, context.Text("cleanup.remove", item.Name), token => cleaner.Remove(installation, null, [item.Id], token)))]
    };
  }
}
