using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Updates PostgreSQL to a new major version.
/// </summary>
public sealed class PostgresOperation(Catalog catalog, DockerClient docker, DatabaseClient database, BackupStore backups, HostFiles files, HealthCheck health, ImageVersions images) : IOperation
{
  /// <inheritdoc/>
  public string Kind => "postgres";

  /// <inheritdoc/>
  public async Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    var data = installation.PathOf("PGDATA_VOL");
    var current = context.From is { } stored ? int.Parse(stored) : installation.PostgresMajor ?? throw new InstallerException("error.version");
    var old = $"{data}-pg{current}";
    var update = (await images.Find(installation, cancellationToken)).FirstOrDefault(update => update.Service == "db");
    var tested = catalog.Latest.PostgresMajor;
    var majors = (update?.Versions ?? []).Select(int.Parse).Append(tested).Append(request.Answers.TryGetValue("version", out var chosen) && context.From is not null ? int.Parse(chosen) : tested).Where(major => major > current).Distinct().Order().ToList();
    if (majors.Count == 0)
    {
      throw new InstallerException("postgres.current", current);
    }

    if (context.From is null && Path.Exists(old))
    {
      throw new InstallerException("postgres.oldFolder", old);
    }

    if (!installation.Env.Keys.Contains("POSTGRES_IMAGE"))
    {
      throw new InstallerException("postgres.updateFirst");
    }

    if (!files.IsMounted(Path.GetDirectoryName(data)!))
    {
      throw new InstallerException("postgres.folder", Path.GetDirectoryName(data)!);
    }

    context.From ??= current.ToString();
    List<Field> fields =
    [
      new Field
      {
        Key = "version",
        Group = "services",
        Type = "choice",
        Required = true,
        Default = (tested > current ? tested : majors[^1]).ToString(),
        Label = catalog.Localized("postgres.target"),
        Help = catalog.Localized("postgres.targetHelp", current),
        Options = [.. majors.Select(major => new FieldOption(major.ToString(), major <= tested ? catalog.Localized("update.tested", major) : catalog.Localized("update.newer", major)))]
      }
    ];
    var answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    var errors = Fields.Validate(fields, answers, installation, context);
    var target = errors.Count == 0 ? int.Parse(answers["version"]) : tested;
    var image = $"pgvector/pgvector:pg{target}";
    return new OperationPlan
    {
      Fields = fields,
      Values = answers,
      Decided = answers,
      Errors = errors,
      Notes = [new Note(context.Text("postgres.keep", old), "setup/backend/operations#update-database")],
      Steps =
      [
        new PlannedStep("images", context.Text("update.images"), token => docker.Pull(image, token)),
        new PlannedStep("backup", context.Text("step.backup"), async token => context.Backup = await backups.Create(installation, true, context.Log, token)),
        new PlannedStep("stop", context.Text("postgres.stop"), token => docker.Compose(context.Manageable, ["stop"], token)),
        new PlannedStep("move", context.Text("postgres.move", old), async token =>
        {
          if (!Path.Exists(old))
          {
            Directory.Move(data, old);
          }

          await files.CreateFolder(data, StepExecutor.Owner(installation), "700", token);
        }),
        new PlannedStep("version", context.Text("postgres.version", target), token =>
        {
          context.Manageable.Env.Set("POSTGRES_IMAGE", image);
          context.Manageable.SaveEnv();
          return Task.CompletedTask;
        }),
        new PlannedStep("database", context.Text("postgres.start"), async token =>
        {
          await docker.Compose(context.Manageable, ["up", "-d", "--force-recreate", Services.Containers["db"]], token);
          await database.Wait(token);
        }),
        new PlannedStep("import", context.Text("postgres.import"), token => backups.RestoreDatabases(context.Manageable, BackupStore.Get(installation, context.Backup!), context.Log, token)),
        new PlannedStep("start", context.Text("step.start"), token => docker.Compose(context.Manageable, ["up", "-d"], token)),
        new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token))
      ]
    };
  }
}
