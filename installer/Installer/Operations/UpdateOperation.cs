using Mml.Installer.Commands;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Updates all or single services.
/// </summary>
public sealed class UpdateOperation(Catalog catalog, DockerClient docker, DeploymentFiles deployment, StepExecutor executor, BackupStore backups, DatabaseClient database, HealthCheck health, ImageVersions images) : IOperation
{
  private static readonly Version Oldest = new(4, 0, 0);

  /// <inheritdoc/>
  public string Kind => "update";

  /// <inheritdoc/>
  public async Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    var from = context.From is { } stored ? Version.Parse(stored) : installation.Version ?? throw new InstallerException("error.version");
    if (from < Oldest)
    {
      throw new InstallerException("error.tooOld", from);
    }

    context.From ??= from.ToString();
    var latest = catalog.Latest;
    var outdated = from < Version.Parse(latest.Version);
    var updates = (await images.Find(installation, cancellationToken)).ToDictionary(update => update.Service);
    List<Field> fields = [.. Services.Containers.Keys.Where(service => service != "mediamtx").SelectMany(service => Selection(service, context, outdated, updates.GetValueOrDefault(service)))];
    var answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    var selected = Services.Containers.Keys.Where(service => answers.GetValueOrDefault(Key(service)) == "true").ToList();
    var applications = selected.Intersect(Services.Applications).ToList();
    var versions = applications.Count == 0 || !outdated ? [] : catalog.Versions.Where(version => Version.Parse(version.Version) > from).ToList();
    var questions = versions.SelectMany(version => version.Questions).ToList();
    if (versions.Count > 0)
    {
      questions.AddRange(await deployment.Conflicts(installation, cancellationToken));
    }

    fields.AddRange(questions);
    answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    var errors = Fields.Validate(fields, answers, installation, context);
    if (selected.Count == 0)
    {
      errors[string.Empty] = context.Text("update.nothing");
    }

    var missing = versions.SelectMany(version => version.Together).Distinct().Except(applications).ToList();
    foreach (var service in missing)
    {
      errors[Key(service)] = context.Text("update.together", latest.Version);
    }

    var changes = versions.SelectMany(version => version.Steps).ToList();
    // The backup is created right before the services stop, so a rollback loses as little as possible.
    List<PlannedStep> steps =
    [
      new PlannedStep("images", context.Text("update.images"), token => Images(selected, versions, answers, context, token)),
      new PlannedStep("backup", context.Text("step.backup"), async token => context.Backup = await backups.Create(installation, true, context.Log, token), "setup/backend/operations")
    ];
    if (selected.Contains("mbus"))
    {
      // A new version only starts, if all features of the old one are in use.
      steps.Add(new PlannedStep("flags", context.Text("update.flags"), token => docker.Run(["exec", Services.Containers["mbus"], "rabbitmqctl", "-q", "enable_feature_flag", "all"], cancellationToken: token)));
    }

    if (versions.Count > 0)
    {
      steps.Add(new PlannedStep("stop", context.Text("update.stop"), token => docker.Compose(context.Manageable, ["stop", Services.Containers["proxy"], Services.Containers["identity"]], token)));
      steps.AddRange(executor.Plan(changes.Where(step => step.Type == "check.queue"), context, answers, "checks"));
      steps.Add(new PlannedStep("stop-media", context.Text("update.stopMedia"), token => docker.Compose(context.Manageable, ["stop", Services.Containers["media"]], token)));
      steps.AddRange(executor.Plan(changes.Where(step => step.Phase.Length == 0 && step.Type != "check.queue"), context, answers, "changes"));
      steps.Add(new PlannedStep("files", context.Text("update.files"), token => deployment.Copy(context.Manageable, answers, token)));
    }

    steps.Add(new PlannedStep("versions", context.Text("update.versions"), _ => SetVersions(selected, answers, context)));
    if (versions.Count > 0)
    {
      steps.Add(new PlannedStep("database", context.Text("install.database"), token => StartDatabase(context, token)));
      steps.AddRange(executor.Plan(changes.Where(step => step.Phase == "database"), context, answers, "database"));
    }

    steps.Add(new PlannedStep("start", context.Text("step.start"), token => Start(selected, versions.Count > 0, context, token)));
    steps.Add(new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token)));
    steps.AddRange(executor.Plan(changes.Where(step => step.Phase == "after"), context, answers, "after"));
    if (versions.Count > 0)
    {
      steps.Add(new PlannedStep("remember", context.Text("update.remember", latest.Version), _ =>
      {
        context.Manageable.Remember(latest.Version);
        return Task.CompletedTask;
      }));
    }

    return new OperationPlan
    {
      Fields = fields,
      Values = answers,
      Decided = answers.Where(answer => answer.Key.StartsWith("version:") || answer.Key.StartsWith("service:")).ToDictionary(),
      Errors = errors,
      Notes = [.. versions.Select(version => new Note(context.Text("update.changes", version.Version), version.Docs)), .. StepExecutor.Notes(changes, context, answers)],
      Steps = steps
    };
  }

  private IEnumerable<Field> Selection(string service, OperationContext context, bool outdated, ServiceUpdate? update)
  {
    var state = context.Installation!.Services.FirstOrDefault(state => state.Name == service);
    var current = state?.Version ?? state?.Image ?? "-";
    if (Services.Applications.Contains(service))
    {
      yield return Service(service, outdated, outdated ? "update.fromTo" : "update.latest", current, catalog.Latest.Version);
      yield break;
    }

    var tested = Tested(state, service);
    var versions = update?.Versions ?? [];
    List<string> offered = service == "db" ? [] : [.. (tested is null ? versions : versions.Prepend(tested)).Distinct().OrderBy(Version.Parse)];
    var major = Version.TryParse(current, out var parsed) ? parsed.Major : 0;
    // The tested version is the safest choice, otherwise the newest one without a new major version.
    var recommended = tested ?? offered.LastOrDefault(version => Version.Parse(version).Major == major) ?? offered.FirstOrDefault();
    var known = update is { Checked: true };
    var text = update is { Rebuilt: true } ? "update.rebuilt" : recommended is not null ? "update.fromTo" : known ? "update.latest" : "update.current";
    yield return Service(service, tested is not null, text, current, recommended ?? string.Empty);
    if (offered.Count > 0)
    {
      yield return new Field
      {
        Key = VersionKey(service),
        Group = "services",
        Type = "choice",
        Required = true,
        Default = recommended!,
        Label = catalog.Localized("update.version"),
        Help = catalog.Localized("update.versionHelp"),
        Options = [.. offered.Select(version => new FieldOption(version, version == tested ? catalog.Localized("update.tested", version) : Version.Parse(version).Major > major ? catalog.Localized("update.major", version) : catalog.Localized("update.newer", version)))],
        When = [new Condition { Value = $"{{answer:{Key(service)}}}", Is = "true" }]
      };
    }
  }

  private Field Service(string service, bool selected, string help, params object[] arguments) =>
    new() { Key = Key(service), Group = "services", Type = "bool", Label = catalog.Localized($"service.{service}"), Help = catalog.Localized(help, arguments), Default = selected ? "true" : "false" };

  private async Task Images(List<string> selected, List<VersionData> versions, Dictionary<string, string> answers, OperationContext context, CancellationToken cancellationToken)
  {
    foreach (var service in selected)
    {
      context.Log(context.Text($"service.{service}"));
      if (Services.Applications.Contains(service))
      {
        await docker.Pull(Services.ApplicationImage(service, catalog.Latest.Images[Services.VersionVariables[service]]), cancellationToken);
      }
      else if (answers.GetValueOrDefault(VersionKey(service)) is { Length: > 0 } version)
      {
        await docker.Pull($"{context.Installation!.Services.First(state => state.Name == service).Image.Split(':')[0]}:{version}", cancellationToken);
      }
      else
      {
        await docker.Compose(context.Manageable, ["pull", "--quiet", Services.Containers[service]], cancellationToken);
      }
    }

    var placeholders = new Placeholders(context.Installation, answers);
    foreach (var image in versions.SelectMany(version => version.Pull).Where(image => placeholders.Matches(image.When)).Select(image => placeholders.Resolve(image.Image)))
    {
      context.Log(image);
      await docker.Pull(image, cancellationToken);
    }
  }

  private async Task StartDatabase(OperationContext context, CancellationToken cancellationToken)
  {
    await docker.Compose(context.Manageable, ["up", "-d", Services.Containers["db"]], cancellationToken);
    await database.Wait(cancellationToken);
  }

  private Task SetVersions(List<string> selected, IReadOnlyDictionary<string, string> answers, OperationContext context)
  {
    var installation = context.Manageable;
    foreach (var service in selected)
    {
      var version = Services.Applications.Contains(service) ? catalog.Latest.Images[Services.VersionVariables[service]] : answers.GetValueOrDefault(VersionKey(service));
      if (version is { Length: > 0 })
      {
        installation.Env.Set(Services.VersionVariables[service], version);
      }
    }

    installation.SaveEnv();
    return Task.CompletedTask;
  }

  private async Task Start(List<string> selected, bool all, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    if (all)
    {
      await docker.Compose(installation, ["up", "-d"], cancellationToken);
      // The content of the proxy files changed, which Compose does not notice.
      await docker.Compose(installation, ["up", "-d", "--no-deps", "--force-recreate", Services.Containers["proxy"]], cancellationToken);
      return;
    }

    await docker.Compose(installation, ["up", "-d", "--no-deps", .. selected.Select(service => Services.Containers[service])], cancellationToken);
  }

  /// <summary>
  /// Returns the version MML was tested with, if it is newer and has the same major version.
  /// </summary>
  private string? Tested(ServiceState? state, string service)
  {
    var variable = Services.VersionVariables.GetValueOrDefault(service);
    return variable is not null && catalog.Latest.Images.TryGetValue(variable, out var tested) && Version.TryParse(state?.Version, out var current)
      && Version.Parse(tested) is var next && next.Major == current.Major && next > current ? tested : null;
  }

  private static string VersionKey(string service) => $"version:{service}";

  private static string Key(string service) => $"service:{service}";
}
