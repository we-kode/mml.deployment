using System.Text.Json;
using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Changes settings and restarts the affected services.
/// </summary>
public sealed class SettingsOperation(Catalog catalog, DockerClient docker, BackupStore backups, HostFiles files, CertificateStore certificates, RecordFolder records, HealthCheck health) : IOperation
{
  private const string Certificate = "CERT_NAME";
  private const string Records = "VOL_RECORDS";
  private const string RecordsMode = "recordsMode";

  /// <inheritdoc/>
  public string Kind => "settings";

  /// <inheritdoc/>
  public async Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    var appSettings = Services.Applications.ToDictionary(service => service, installation.ReadAppSettings);
    var fields = catalog.Settings.Fields.Where(field => installation.Supports(field.From) && HasPath(installation, field)).Select(field => field.Key switch
    {
      Certificate => WithCertificates(installation, field),
      // Only asked, if the folder changes.
      RecordsMode => field with { When = [new Condition { Value = $"{{answer:{Records}}}", Not = installation.Env.Get(Records) ?? string.Empty }] },
      _ => field
    }).ToList();
    // Passwords and keys are never sent, an empty answer keeps them.
    var values = fields.ToDictionary(field => field.Key, field => field.Type == "password" ? string.Empty : Read(installation, appSettings, field) is { Length: > 0 } value ? value : field.Default);
    var answers = Fields.Complete(fields, values, request.Answers);
    // A whole file is written first, so changes of single values are not lost.
    var changed = fields.Where(field => field.Targets.Count > 0 && (answers[field.Key] != values[field.Key] || (context.Resuming && request.Answers.ContainsKey(field.Key)))).OrderBy(field => field.Type != "document").ToList();
    var services = Services.Containers.Keys.Where(service => changed.Any(field => field.Services.Contains(service))).ToList();
    var unknown = installation.Env.Keys.Except(catalog.Settings.Internal).Except(catalog.Settings.Fields.SelectMany(field => field.Targets).Where(target => target.StartsWith("env:")).Select(target => target[4..])).ToList();
    var errors = Fields.Validate(fields, answers, installation, context);
    // A file, which is missing already, does not prevent other changes.
    foreach (var field in fields.Except(changed).Where(field => field.Type == "document"))
    {
      errors.Remove(field.Key);
    }

    foreach (var field in changed.Where(field => field.Type == "document" && !errors.ContainsKey(field.Key)))
    {
      if (await DocumentError(installation, field, answers[field.Key], context, cancellationToken) is { } error)
      {
        errors[field.Key] = context.Text("settings.invalidFile", error);
      }
    }

    var (from, to) = (string.Empty, string.Empty);
    if (changed.Any(field => field.Key == Records) && !errors.ContainsKey(Records))
    {
      from = installation.PathOf(Records);
      to = System.IO.Path.GetFullPath(System.IO.Path.Combine(installation.Folder, answers[Records]));
      if (!context.Resuming && (Contains(from, to) || Contains(to, from)))
      {
        errors[Records] = context.Text("records.nested", from);
      }
    }

    return new OperationPlan
    {
      Fields = fields,
      Values = values,
      Errors = errors,
      Notes = [.. unknown.Count == 0 ? [] : new[] { new Note(context.Text("settings.unknown", string.Join(", ", unknown))) }, .. from.Length == 0 ? [] : new[] { new Note(context.Text("records.keep", from)) }],
      Decided = from.Length == 0 ? new Dictionary<string, string>() : new Dictionary<string, string> { [RecordsMode] = answers[RecordsMode] },
      Steps = changed.Count == 0 ? [] :
      [
        new PlannedStep("backup", context.Text("step.backupConfiguration"), async token => context.Backup = await backups.Create(installation, false, context.Log, token)),
        .. from.Length == 0 ? [] : MoveRecords(from, to, answers[RecordsMode] == "copy", context),
        .. changed.Select(field => new PlannedStep($"set/{field.Key}", Title(field, values, answers, context), token => Write(context.Manageable, field, answers[field.Key], token), field.Docs)),
        new PlannedStep("start", context.Text("settings.restart", string.Join(", ", services.Select(service => context.Text($"service.{service}")))), token => Restart(context.Manageable, services, token)),
        new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token))
      ]
    };
  }

  private List<PlannedStep> MoveRecords(string from, string to, bool copy, OperationContext context)
  {
    List<PlannedStep> steps = [new PlannedStep("records/stop", context.Text("records.stop"), token => docker.Compose(context.Manageable, ["stop", Services.Containers["media"]], token))];
    if (copy)
    {
      steps.Add(new PlannedStep("records/copy", context.Text("records.copy", to), token => records.Copy(from, to, StepExecutor.Owner(context.Manageable), token)));
    }

    steps.Add(new PlannedStep("records/check", context.Text("records.check", to), token => records.Verify(from, to, token)));
    return steps;
  }

  private static bool Contains(string folder, string path) => $"{path}/".Replace('\\', '/').StartsWith($"{folder.TrimEnd('/')}/".Replace('\\', '/'), StringComparison.Ordinal);

  /// <summary>
  /// Whether the place of a configuration file is known. Without its variable only this file can not be changed.
  /// </summary>
  private static bool HasPath(Installation installation, Field field)
  {
    try
    {
      return field.Targets.Count == 0 || !field.Targets[0].StartsWith("file:") || Path(installation, field.Targets[0][5..]).Length > 0;
    }
    catch (InstallerException)
    {
      return false;
    }
  }

  private Field WithCertificates(Installation installation, Field field)
  {
    var current = installation.Env.Get(Certificate) ?? string.Empty;
    var options = certificates.Options(installation.PathOf("VOL_CERTS", "./certs")).ToList();
    if (current.Length > 0 && options.All(option => option.Value != current))
    {
      options.Insert(0, new FieldOption(current, new LocalizedText { ["en"] = current }));
    }

    return field with { Options = options };
  }

  private static string Title(Field field, Dictionary<string, string> values, Dictionary<string, string> answers, OperationContext context)
  {
    var label = field.Label.In(context.Language);
    return field.Type is "document" or "password" ? context.Text("settings.changeFile", label) : context.Text("settings.change", label, Shown(field, values[field.Key], context), Shown(field, answers[field.Key], context));
  }

  private static string? Read(Installation installation, Dictionary<string, JsonSettings> appSettings, Field field)
  {
    if (field.Targets.Count == 0)
    {
      return null;
    }

    var (place, key) = Split(field.Targets[0]);
    return place switch
    {
      "env" => installation.Env.Get(key),
      "file" => Path(installation, key) is var path && File.Exists(path) ? HiddenSecrets.Hide(File.ReadAllText(path), field.Format) : null,
      _ => appSettings[place].Get(key)
    };
  }

  private async Task Write(Installation installation, Field field, string value, CancellationToken cancellationToken)
  {
    if (field.Key == Certificate)
    {
      value = await certificates.Use(value, installation.PathOf("VOL_CERTS", "./certs"), cancellationToken);
    }

    foreach (var target in field.Targets)
    {
      var (place, key) = Split(target);
      switch (place)
      {
        case "file":
          await WriteFile(installation, Path(installation, key), value, field.Format, cancellationToken);
          break;
        case "env" when value.Length == 0:
          installation.Env.Remove(key);
          installation.SaveEnv();
          break;
        case "env":
          installation.Env.Set(key, value);
          installation.SaveEnv();
          break;
        default:
          var settings = installation.ReadAppSettings(place);
          if (field.Type == "list")
          {
            settings.SetList(key, value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
          }
          else
          {
            settings.Set(key, value);
          }

          await File.WriteAllTextAsync(installation.AppSettings(place), settings.ToString(), cancellationToken);
          break;
      }
    }
  }

  private async Task WriteFile(Installation installation, string path, string value, string? format, CancellationToken cancellationToken)
  {
    if (value.Length == 0)
    {
      File.Delete(path);
      return;
    }

    if (File.Exists(path))
    {
      // Owner and mode stay the same.
      await File.WriteAllTextAsync(path, HiddenSecrets.Restore(value, await File.ReadAllTextAsync(path, cancellationToken), format), cancellationToken);
      return;
    }

    var text = value.ReplaceLineEndings("\n") + "\n";
    await files.Write(path, text, StepExecutor.Owner(installation), "644", cancellationToken);
  }

  private async Task<string?> DocumentError(Installation installation, Field field, string value, OperationContext context, CancellationToken cancellationToken)
  {
    if (value.Length == 0)
    {
      return null;
    }

    if (field.Format == "yaml")
    {
      return await ComposeError(installation, value, cancellationToken);
    }

    try
    {
      var path = Path(installation, Split(field.Targets[0]).Key);
      var text = File.Exists(path) ? HiddenSecrets.Restore(value, await File.ReadAllTextAsync(path, cancellationToken), field.Format) : value;
      return HiddenSecrets.IsIncomplete(text) ? context.Text("settings.hiddenSecret", HiddenSecrets.Hidden) : null;
    }
    catch (Exception ex) when (ex is JsonException or InvalidOperationException)
    {
      return ex.Message;
    }
  }

  private async Task<string?> ComposeError(Installation installation, string value, CancellationToken cancellationToken)
  {
    var draft = System.IO.Path.Combine(installation.StateFolder, "draft.override.yml");
    await files.Write(draft, value, "0:0", "600", cancellationToken);
    try
    {
      var original = new[] { "docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml" }.Select(name => System.IO.Path.Combine(installation.Folder, name)).FirstOrDefault(File.Exists) ?? installation.ComposeFiles.FirstOrDefault();
      var result = await docker.Try(["compose", "--project-directory", installation.Folder, .. original is null ? [] : new[] { "-f", original }, "-f", draft, "--env-file", installation.EnvPath, "config", "--quiet"], cancellationToken: cancellationToken);
      return result.ExitCode == 0 ? null : result.Error.Trim().Replace(draft, "docker-compose.override.yml");
    }
    finally
    {
      File.Delete(draft);
    }
  }

  private async Task Restart(Installation installation, List<string> services, CancellationToken cancellationToken)
  {
    var livestreams = installation.Env.Get("COMPOSE_PROFILES")?.Split(',').Contains("livestreams") == true;
    // A mistake in the files is found before a service is stopped.
    await docker.Compose(installation, ["config", "--quiet"], cancellationToken);
    if (!livestreams && installation.Services.Any(service => service.Name == "mediamtx"))
    {
      await docker.Run(["rm", "-f", Services.Containers["mediamtx"]], cancellationToken: cancellationToken);
    }

    var containers = services.Where(service => livestreams || service != "mediamtx").Select(service => Services.Containers[service]).ToList();
    if (containers.Count > 0)
    {
      await docker.Compose(installation, ["up", "-d", "--no-deps", "--force-recreate", .. containers], cancellationToken);
    }
  }

  private static string Shown(Field field, string value, OperationContext context) =>
    value.Length == 0 ? context.Text("settings.empty") : field.Options.FirstOrDefault(option => option.Value == value)?.Label.In(context.Language) ?? value;

  private static string Path(Installation installation, string target) => System.IO.Path.GetFullPath(new Placeholders(installation, new Dictionary<string, string>()).Resolve(target));

  private static (string Place, string Key) Split(string target) => (target[..target.IndexOf(':')], target[(target.IndexOf(':') + 1)..]);
}
