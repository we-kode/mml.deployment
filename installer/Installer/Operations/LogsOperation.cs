using System.IO.Compression;
using Mml.Installer.Commands;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Exports the logs of all services without secrets.
/// </summary>
public sealed class LogsOperation(DockerClient docker) : IOperation
{
  /// <inheritdoc/>
  public string Kind => "logs";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Installation ?? throw new InstallerException("error.notInstalled");
    List<Field> fields = [new Field { Key = "days", Type = "number", Required = true, Default = "7", Label = new LocalizedText { ["en"] = context.Text("logs.days") } }];
    var answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    return Task.FromResult(new OperationPlan
    {
      Fields = fields,
      Values = answers,
      Errors = Fields.Validate(fields, answers, installation, context),
      Notes = [new Note(context.Text("logs.note"))],
      Steps = [new PlannedStep("logs", context.Text("logs.step"), token => Export(installation, context, int.Parse(answers["days"]), token))]
    });
  }

  private async Task Export(Installation installation, OperationContext context, int days, CancellationToken cancellationToken)
  {
    var redactor = Redactor.For(installation);
    var name = $"logs-{DateTime.UtcNow:yyyy-MM-dd-HHmmss}.zip";
    Directory.CreateDirectory(installation.ExportFolder);
    await using var file = File.Create(Path.Combine(installation.ExportFolder, name));
    using var archive = new ZipArchive(file, ZipArchiveMode.Create);
    foreach (var service in installation.Services)
    {
      context.Log(context.Text($"service.{service.Name}"));
      var logs = await docker.Try(["logs", "--timestamps", "--since", $"{days * 24L}h", Services.Containers[service.Name]], cancellationToken: cancellationToken);
      await Add(archive, $"{service.Name}.log", redactor.Clean(logs.Output + logs.Error), cancellationToken);
    }

    if (installation.Manageable)
    {
      var errors = Path.Combine(installation.PathOf("PROXY_LOGS", "./reverse-proxy/logs"), "error.log");
      if (File.Exists(errors))
      {
        await Add(archive, "proxy-errors.log", redactor.Clean(await File.ReadAllTextAsync(errors, cancellationToken)), cancellationToken);
      }
    }

    context.Results.Add(new ResultValue(context.Text("logs.file"), name, true));
  }

  private static async Task Add(ZipArchive archive, string name, string text, CancellationToken cancellationToken)
  {
    await using var writer = new StreamWriter(archive.CreateEntry(name).Open());
    await writer.WriteAsync(text.AsMemory(), cancellationToken);
  }
}
