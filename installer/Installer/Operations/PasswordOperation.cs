using Mml.Installer.Commands;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Renews the passwords the services use to reach each other.
/// </summary>
public sealed class PasswordOperation(Catalog catalog, DockerClient docker, CredentialStore credentials, BackupStore backups, HealthCheck health) : IOperation
{
  private static readonly Dictionary<string, string> Selections = new()
  {
    ["rootPassword"] = "renewDatabase",
    ["identityPassword"] = "renewDatabase",
    ["mediaPassword"] = "renewDatabase",
    ["cachePassword"] = "renewCache",
    ["messageBusPassword"] = "renewMessageBus"
  };
  private static readonly Dictionary<string, string> Names = new()
  {
    ["rootUser"] = "renewDatabase",
    ["identityUser"] = "renewDatabase",
    ["mediaUser"] = "renewDatabase",
    ["messageBusUser"] = "renewMessageBus"
  };

  /// <inheritdoc/>
  public string Kind => "passwords";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Manageable;
    // While an interrupted change continues, the configuration may already contain the new names.
    var names = CurrentNames(installation);
    List<Field> fields =
    [
      .. catalog.Passwords.Selection,
      .. catalog.Passwords.Fields.Take(1),
      .. catalog.Install.Where(field => names.ContainsKey(field.Key)).Select(field => For(Names, field) with { Default = names[field.Key], Pattern = names[field.Key] == request.Answers.GetValueOrDefault(field.Key, names[field.Key]) ? null : field.Pattern }),
      .. catalog.Passwords.Fields.Skip(1).Select(field => For(Selections, field))
    ];
    var answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    var errors = Fields.Validate(fields, answers, installation, context);
    if (answers["passwordMode"] == "own" && answers["renewDatabase"] == "true")
    {
      foreach (var key in new[] { "rootUser", "identityUser", "mediaUser" }.Where(key => names.Any(name => name.Key != key && name.Key != "messageBusUser" && (name.Value == answers[key] || answers[name.Key] == answers[key])) && answers[key] != names[key]))
      {
        errors.TryAdd(key, context.Text("install.nameUsed"));
      }
    }

    if (catalog.Passwords.Selection.All(field => answers[field.Key] != "true"))
    {
      errors[string.Empty] = context.Text("update.nothing");
    }

    string[] applications = [Services.Containers["identity"], Services.Containers["media"]];
    return Task.FromResult(new OperationPlan
    {
      Fields = fields,
      Values = answers.Where(answer => !Selections.ContainsKey(answer.Key)).ToDictionary(),
      Decided = answers.Where(answer => names.ContainsKey(answer.Key)).ToDictionary(),
      Errors = errors,
      Notes = [new Note(context.Text("passwords.note")), new Note(context.Text("passwords.root", Path.Combine(installation.PathOf("SECRETS_VOL"), installation.Env.Get("POSTGRES_PASSWORD_FILE") ?? string.Empty)))],
      Steps =
      [
        new PlannedStep("backup", context.Text("step.backupConfiguration"), async token => context.Backup = await backups.Create(installation, false, context.Log, token)),
        new PlannedStep("prepare", context.Text("passwords.prepare"), token => credentials.SavePending(installation, Wanted(installation, answers), token)),
        new PlannedStep("stop", context.Text("passwords.stop"), token => docker.Compose(context.Manageable, ["stop", .. applications], token)),
        new PlannedStep("accounts", context.Text("passwords.accounts"), token => credentials.ChangeAccounts(CredentialStore.Pending(installation)!, [CredentialStore.TryRead(installation)], token)),
        new PlannedStep("files", context.Text("passwords.files"), token => credentials.Write(context.Manageable, CredentialStore.Pending(installation)!, token)),
        new PlannedStep("start", context.Text("step.start"), token => docker.Compose(context.Manageable, ["up", "-d", "--no-deps", "--force-recreate", Services.Containers["cache"], .. applications], token)),
        new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token)),
        new PlannedStep("finish", context.Text("passwords.finish"), _ =>
        {
          CredentialStore.ClearPending(installation);
          return Task.CompletedTask;
        })
      ]
    });
  }

  /// <summary>
  /// Returns the entered password or a new random one.
  /// </summary>
  public static string Entered(IReadOnlyDictionary<string, string> answers, string key) =>
    answers.GetValueOrDefault("passwordMode") == "own" && answers.GetValueOrDefault(key) is { Length: > 0 } password ? password : CredentialStore.Generate();

  private static Dictionary<string, string> CurrentNames(Installation installation)
  {
    var current = CredentialStore.Read(installation);
    var names = new Dictionary<string, string> { ["rootUser"] = current.Root.User, ["identityUser"] = current.Databases["identity"].User, ["mediaUser"] = current.Databases["media"].User };
    // Two different users of the message bus were created by the admin and stay as they are.
    if (current.MessageBus.Values.Select(account => account.User).Distinct().Count() == 1)
    {
      names["messageBusUser"] = current.MessageBus["identity"].User;
    }

    return names;
  }

  private static Field For(Dictionary<string, string> selections, Field field) =>
    selections.TryGetValue(field.Key, out var selection) ? field with { When = [.. field.When, new Condition { Value = $"{{answer:{selection}}}", Is = "true" }] } : field;

  private static Credentials Wanted(Installation installation, IReadOnlyDictionary<string, string> answers)
  {
    var current = CredentialStore.Read(installation);
    string Name(string key, string name) => answers["passwordMode"] == "own" ? answers.GetValueOrDefault(key, name) : name;
    if (answers["renewDatabase"] == "true")
    {
      current = current with
      {
        Root = new Account(Name("rootUser", current.Root.User), Entered(answers, "rootPassword")),
        Databases = current.Databases.ToDictionary(entry => entry.Key, entry => new Account(Name($"{entry.Key}User", entry.Value.User), Entered(answers, $"{entry.Key}Password")))
      };
    }

    if (answers["renewCache"] == "true")
    {
      current = current with { Cache = Entered(answers, "cachePassword") };
    }

    if (answers["renewMessageBus"] == "true")
    {
      var password = Entered(answers, "messageBusPassword");
      current = current with { MessageBus = current.MessageBus.ToDictionary(entry => entry.Key, entry => new Account(Name("messageBusUser", entry.Value.User), password)) };
    }

    return current;
  }
}
