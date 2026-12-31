using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Executes the steps of versions and guides.
/// </summary>
public sealed class StepExecutor(DockerClient docker, DatabaseClient database, HostFiles files, InstallerOptions options)
{
  /// <summary>
  /// The user of the services, if none is configured.
  /// </summary>
  public const string DefaultOwner = "1001:1001";

  /// <summary>
  /// Returns the steps, whose conditions match.
  /// </summary>
  public IEnumerable<PlannedStep> Plan(IEnumerable<Step> steps, OperationContext context, IReadOnlyDictionary<string, string> answers, string prefix)
  {
    var placeholders = new Placeholders(context.Installation, answers);
    return steps.Where(step => step.Type != "manual" && placeholders.Matches(step.When))
      .Select(step => new PlannedStep($"{prefix}/{step.Id}", placeholders.Resolve(step.Title.In(context.Language)), token => Execute(step, context, answers, token), step.Docs));
  }

  /// <summary>
  /// Returns the manual steps, whose conditions match.
  /// </summary>
  public static IEnumerable<Note> Notes(IEnumerable<Step> steps, OperationContext context, IReadOnlyDictionary<string, string> answers)
  {
    var placeholders = new Placeholders(context.Installation, answers);
    return steps.Where(step => step.Type == "manual" && placeholders.Matches(step.When)).Select(step => new Note(placeholders.Resolve(step.Title.In(context.Language)), step.Docs));
  }

  /// <summary>
  /// Returns the owner of the files of the services.
  /// </summary>
  public static string Owner(Installation installation) => $"{Id(installation, "UID")}:{Id(installation, "GID")}";

  /// <summary>
  /// Copies the trusted root certificates of the server.
  /// </summary>
  public async Task TrustCertificates(string target, string owner, CancellationToken cancellationToken)
  {
    if (!File.Exists(target))
    {
      var source = File.Exists(options.RootCertificates) ? options.RootCertificates : "/etc/ssl/certs/ca-certificates.crt";
      await files.Write(target, await File.ReadAllTextAsync(source, cancellationToken), owner, "644", cancellationToken);
    }
  }

  private async Task Execute(Step step, OperationContext context, IReadOnlyDictionary<string, string> answers, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    var placeholders = new Placeholders(installation, answers);
    var value = placeholders.Resolve(step.Value);
    var path = placeholders.Resolve(step.Path);
    switch (step.Type)
    {
      case "env.set":
        installation.Env.Set(step.Key, value);
        installation.SaveEnv();
        break;
      case "env.remove":
        installation.Env.Remove(step.Key);
        installation.SaveEnv();
        break;
      case "env.rename":
        if (installation.Env.Get(step.Key) is { } current)
        {
          installation.Env.Set(value, current);
          installation.Env.Remove(step.Key);
          installation.SaveEnv();
        }

        break;
      case "json.set":
        Edit(installation, step, settings => settings.Set(step.Key, value));
        break;
      case "json.remove":
        Edit(installation, step, settings => settings.Remove(step.Key));
        break;
      case "json.rename":
        Edit(installation, step, settings => settings.Rename(step.Key, value));
        break;
      case "dir.create":
        await files.CreateFolder(path, Owner(installation), step.Mode.Length > 0 ? step.Mode : "755", cancellationToken);
        break;
      case "certs.trust":
        await TrustCertificates(path, Owner(installation), cancellationToken);
        break;
      case "sql":
        await database.Execute(DatabaseClient.Of(installation, step.Service).Name, value, null, cancellationToken);
        break;
      case "restart":
        await docker.Compose(installation, ["up", "-d", "--no-deps", "--force-recreate", .. step.Services.Select(service => Services.Containers[service])], cancellationToken);
        break;
      case "check.queue":
        await CheckQueue(step.Key, cancellationToken);
        break;
      case "check.url":
        await CheckUrl(installation, value, cancellationToken);
        break;
      default:
        throw new InvalidOperationException(step.Type);
    }
  }

  private async Task CheckQueue(string queue, CancellationToken cancellationToken)
  {
    for (var attempt = 0; attempt < 30; attempt++)
    {
      var result = await docker.Try(["exec", Services.Containers["mbus"], "rabbitmqctl", "-q", "list_queues", "--no-table-headers", "name", "messages"], cancellationToken: cancellationToken);
      var line = result.Output.Split('\n').Select(line => line.Split('\t', StringSplitOptions.TrimEntries)).FirstOrDefault(parts => parts[0] == queue);
      if (result.ExitCode == 0 && (line is null || line.ElementAtOrDefault(1) == "0"))
      {
        return;
      }

      await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }

    throw new InstallerException("error.queue", queue);
  }

  /// <summary>
  /// Checks an address from the network of the services, with the certificates they trust.
  /// </summary>
  public async Task CheckUrl(Installation installation, string url, CancellationToken cancellationToken)
  {
    var result = await docker.Try(["run", "--rm", "--network", "wekode.mml", "-v", $"{installation.PathOf("VOL_CERTS")}:/etc/ssl/certs:ro", options.Image, "probe", url], cancellationToken: cancellationToken);
    if (result.ExitCode != 0)
    {
      throw new InstallerException("error.url", url, result.Error.Trim());
    }
  }

  private static void Edit(Installation installation, Step step, Action<JsonSettings> edit)
  {
    var settings = installation.ReadAppSettings(step.Service);
    edit(settings);
    File.WriteAllText(installation.AppSettings(step.Service), settings.ToString());
  }

  private static string Id(Installation installation, string key) => installation.Env.Get(key) is { Length: > 0 } id ? id : "1001";
}
