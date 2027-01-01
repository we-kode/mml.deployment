using Mml.Installer.Data;
using Mml.Installer.Discovery;
using Mml.Installer.Operations;

namespace Mml.Installer.Terminal;

/// <summary>
/// Guides through the operations in the terminal.
/// </summary>
public sealed class TerminalUi(Catalog catalog, InstallationFinder finder, OperationManager manager)
{
  private const string Documentation = "https://we-kode.github.io/mml.project/";
  private string language = "en";

  /// <summary>
  /// Executes a command and returns the exit code: 0 success, 1 failure, 2 missing or invalid input.
  /// </summary>
  public async Task<int> Run(Arguments arguments, CancellationToken cancellationToken)
  {
    language = arguments.Language;
    switch (arguments.Command)
    {
      case "":
        return await Menu(cancellationToken);
      case "status":
        await Status(cancellationToken);
        return 0;
      case "resume":
        await manager.Resume(arguments.Answers, language, cancellationToken);
        return await Follow();
      case "rollback":
        await manager.RollBack(language, cancellationToken);
        return await Follow();
      case "discard":
        manager.Discard();
        return 0;
      case "backups":
        await Backups(cancellationToken);
        return 0;
      default:
        var request = new OperationRequest { Kind = arguments.Command, Name = arguments.Name, Answers = arguments.Answers };
        return await Execute(request, arguments.Yes, arguments.DryRun, cancellationToken);
    }
  }

  private async Task<int> Menu(CancellationToken cancellationToken)
  {
    if (Console.IsInputRedirected)
    {
      Console.WriteLine(Text("terminal.help"));
      return 2;
    }

    while (true)
    {
      await Status(cancellationToken);
      var installation = await finder.Find(cancellationToken);
      string[] entries = manager.Unfinished is not null ? ["resume", "rollback", "discard"]
        : installation is null ? ["install"]
        : installation.Manageable ? ["update", "settings", .. catalog.Guides.Where(guide => installation.Supports(guide.From)).Select(guide => $"guide {guide.Id}"), "passwords", .. installation.Supports(PagesOperation.From) ? ["pages"] : Array.Empty<string>(), "backup", "restore", "postgres", "export", "logs", "cleanup"] : ["backup", "export", "logs", "cleanup"];
      Console.WriteLine();
      for (var index = 0; index < entries.Length; index++)
      {
        var parts = entries[index].Split(' ');
        Console.WriteLine($"  {index + 1}  {(parts.Length > 1 ? catalog.Guides.First(guide => guide.Id == parts[1]).Title.In(language) : Text($"action.{parts[0]}"))}");
      }

      Console.WriteLine($"  0  {Text("action.finish")}");
      if (!int.TryParse(Ask(Text("terminal.choose"), "0"), out var choice) || choice < 0 || choice > entries.Length)
      {
        continue;
      }

      if (choice == 0)
      {
        return 0;
      }

      try
      {
        await Execute(entries[choice - 1], cancellationToken);
      }
      catch (InstallerException ex)
      {
        Error(Text(ex.Key, ex.Arguments));
      }
    }
  }

  private async Task Execute(string entry, CancellationToken cancellationToken)
  {
    var parts = entry.Split(' ');
    var name = parts.ElementAtOrDefault(1) ?? string.Empty;
    switch (parts[0])
    {
      case "resume":
        await manager.Resume(new Dictionary<string, string>(), language, cancellationToken);
        await Follow();
        return;
      case "rollback":
        await manager.RollBack(language, cancellationToken);
        await Follow();
        return;
      case "discard":
        manager.Discard();
        return;
      case "restore":
        var backups = await Backups(cancellationToken);
        if (!int.TryParse(Ask(Text("terminal.choose"), "0"), out var choice) || choice < 1 || choice > backups.Count)
        {
          return;
        }

        name = backups[choice - 1].Name;
        break;
    }

    await Execute(new OperationRequest { Kind = parts[0], Name = name }, false, false, cancellationToken);
  }

  private async Task<int> Execute(OperationRequest request, bool yes, bool dryRun, CancellationToken cancellationToken)
  {
    var interactive = !yes && !dryRun && !Console.IsInputRedirected;
    var plan = await manager.Plan(request, language, cancellationToken);
    if (interactive)
    {
      (request, plan) = await Questions(request, plan, cancellationToken);
    }

    foreach (var note in plan.Notes)
    {
      Console.WriteLine($"  i  {note.Text}{Link(note.Docs)}");
    }

    foreach (var (key, error) in plan.Errors)
    {
      Error(key.Length > 0 ? $"{key}: {error}" : error);
    }

    if (plan.Errors.Count > 0)
    {
      return 2;
    }

    if (plan.Steps.Count == 0)
    {
      Console.WriteLine(Text("error.noChanges"));
      return 0;
    }

    Console.WriteLine();
    Console.WriteLine(Text("terminal.steps"));
    foreach (var step in plan.Steps)
    {
      Console.WriteLine($"  -  {step.Title}");
    }

    if (dryRun)
    {
      return 0;
    }

    if (!yes)
    {
      if (!interactive)
      {
        Error(Text("terminal.confirmMissing"));
        return 2;
      }

      if (!IsYes(Ask(Text("terminal.start"), Text("terminal.no"))))
      {
        return 0;
      }
    }

    await manager.Start(request, language, cancellationToken);
    return await Follow();
  }

  private async Task<(OperationRequest Request, OperationPlan Plan)> Questions(OperationRequest request, OperationPlan plan, CancellationToken cancellationToken)
  {
    var answers = request.Answers.ToDictionary();
    if (request.Kind == "settings")
    {
      return await ChooseSettings(request, plan, answers, cancellationToken);
    }

    var asked = answers.Keys.ToHashSet();
    while (true)
    {
      var installation = await finder.Find(cancellationToken);
      foreach (var field in plan.Fields.Where(field => asked.Add(field.Key)))
      {
        var known = Fields.Complete(plan.Fields, plan.Values, answers);
        if (new Placeholders(installation, known).Matches(field.When))
        {
          if (field.Type == "info")
          {
            Console.WriteLine($"\n{field.Label.In(language)}{Link(field.Docs)}\n{field.Help?.In(language)}");
            continue;
          }

          answers[field.Key] = AskField(field, known[field.Key]);
        }
      }

      request = request with { Answers = answers };
      plan = await manager.Plan(request, language, cancellationToken);
      var wrong = plan.Fields.Where(field => plan.Errors.ContainsKey(field.Key)).ToList();
      if (wrong.Count == 0 && plan.Fields.All(field => asked.Contains(field.Key)))
      {
        return (request, plan);
      }

      foreach (var field in wrong.Where(field => asked.Remove(field.Key)))
      {
        Error($"{Name(field)}: {plan.Errors[field.Key]}");
      }
    }
  }

  private async Task<(OperationRequest Request, OperationPlan Plan)> ChooseSettings(OperationRequest request, OperationPlan plan, Dictionary<string, string> answers, CancellationToken cancellationToken)
  {
    while (true)
    {
      var installation = await finder.Find(cancellationToken);
      var known = Fields.Complete(plan.Fields, plan.Values, answers);
      var fields = plan.Fields.Where(field => !field.Locked && new Placeholders(installation, known).Matches(field.When)).ToList();
      for (var index = 0; index < fields.Count; index++)
      {
        Console.WriteLine($"  {index + 1,2}  {fields[index].Label.In(language)}: {known[fields[index].Key]}{(plan.Errors.TryGetValue(fields[index].Key, out var error) ? $"  ! {error}" : string.Empty)}");
      }

      if (!int.TryParse(Ask(Text("terminal.chooseSetting"), "0"), out var choice) || choice < 1 || choice > fields.Count)
      {
        return (request, plan);
      }

      var field = fields[choice - 1];
      answers[field.Key] = AskField(field, known[field.Key]);
      request = request with { Answers = answers };
      plan = await manager.Plan(request, language, cancellationToken);
    }
  }

  private string AskField(Field field, string value)
  {
    Console.WriteLine();
    if (field.Detail is not null)
    {
      Console.WriteLine(field.Detail);
    }

    if (field.Help is not null || field.Docs is not null)
    {
      Console.WriteLine($"  {field.Help?.In(language)}{Link(field.Docs)}");
    }

    var label = Name(field) + (field.Required ? " *" : string.Empty);
    switch (field.Type)
    {
      case "password":
        Console.Write($"{(field.Required ? label : $"{label} ({Text("terminal.generated")})")}: ");
        return ReadPassword();
      case "bool":
        return IsYes(Ask(label, Text(value == field.On ? "terminal.yes" : "terminal.no"))) ? field.On : field.Off;
      case "choice":
        for (var index = 0; index < field.Options.Count; index++)
        {
          Console.WriteLine($"  {index + 1}  {field.Options[index].Label.In(language)}{(field.Options[index].Help is { } help ? $"\n     {help.In(language)}" : string.Empty)}");
        }

        var current = field.Options.ToList().FindIndex(option => option.Value == value) + 1;
        return int.TryParse(Ask(label, current > 0 ? current.ToString() : string.Empty), out var choice) && choice >= 1 && choice <= field.Options.Count ? field.Options[choice - 1].Value : value;
      case "document" or "merge":
        var path = Ask($"{label}: {Text("terminal.file")} ({Text("terminal.optional")})", string.Empty);
        try
        {
          return path switch { "" => value, "-" => string.Empty, _ => File.ReadAllText(path) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
          throw new InstallerException("error.argument", path);
        }

      default:
        var answer = Ask(field.Required ? label : $"{label} ({Text("terminal.optional")})", value);
        return answer == "-" && !field.Required ? string.Empty : answer;
    }
  }

  private async Task<int> Follow()
  {
    var printed = 0;
    var statuses = new Dictionary<int, string>();
    OperationState state;
    bool finished;
    do
    {
      finished = manager.Completion.IsCompleted;
      state = manager.State!;
      for (var index = 0; index < state.Steps.Count; index++)
      {
        var step = state.Steps[index];
        if (step.Status != "open" && statuses.GetValueOrDefault(index) != step.Status)
        {
          statuses[index] = step.Status;
          Console.WriteLine($"  [{index + 1}/{state.Steps.Count}] {step.Title} - {Text($"status.{step.Status}")}");
        }
      }

      for (; printed < state.Log.Count; printed++)
      {
        Console.WriteLine($"       {state.Log[printed].TrimEnd().Replace("\n", "\n       ")}");
      }

      if (!finished)
      {
        await Task.Delay(300);
      }
    }
    while (!finished);

    Console.WriteLine();
    if (state.Status != "done")
    {
      Error(state.Error ?? string.Empty);
      Console.WriteLine(Text(state.CanRollBack ? "terminal.rollback" : "terminal.retry"));
      return 1;
    }

    Console.WriteLine(Text("terminal.done"));
    foreach (var result in state.Results)
    {
      Console.WriteLine($"  {result.Label}: {(result.Download ? $"exports/{result.Value}" : result.Value)}");
    }

    foreach (var note in state.Notes)
    {
      Console.WriteLine($"  i  {note.Text}{Link(note.Docs)}");
    }

    return 0;
  }

  private async Task Status(CancellationToken cancellationToken)
  {
    var installation = await finder.Find(cancellationToken);
    Console.WriteLine();
    if (installation is null)
    {
      Console.WriteLine(Text("error.notInstalled"));
      return;
    }

    Console.WriteLine($"{installation.Env.Get("INSTANCE") ?? "My Media Lib"}  {installation.Version}  {installation.Folder}");
    foreach (var service in installation.Services)
    {
      Console.WriteLine($"  {(service.Ready ? "ok" : "! ")}  {Text($"service.{service.Name}"),-16} {service.Image}  {service.Health ?? service.State}");
    }

    if (installation.Version is { } version && version < Version.Parse(catalog.Latest.Version))
    {
      Console.WriteLine(Text("overview.updateAvailable", catalog.Latest.Version));
    }

    if (manager.Unfinished is { } journal)
    {
      Error(Text("overview.unfinished", Text($"action.{journal.Request.Kind}")));
    }
  }

  private async Task<IReadOnlyList<BackupInfo>> Backups(CancellationToken cancellationToken)
  {
    var backups = BackupStore.List(await finder.Find(cancellationToken) ?? throw new InstallerException("error.notInstalled"));
    for (var index = 0; index < backups.Count; index++)
    {
      Console.WriteLine($"  {index + 1}  {backups[index].Name}  {backups[index].Identity}  {Text(backups[index].Dumps.Count > 0 ? "backup.full" : "backup.configuration")}");
    }

    return backups;
  }

  private static string Ask(string label, string value)
  {
    Console.Write(value.Length > 0 ? $"{label} [{value}]: " : $"{label}: ");
    return (Console.ReadLine() ?? throw new InstallerException("error.stopped")) is { Length: > 0 } answer ? answer : value;
  }

  private static string ReadPassword()
  {
    var password = string.Empty;
    ConsoleKeyInfo key;
    while ((key = Console.ReadKey(true)).Key != ConsoleKey.Enter)
    {
      password = key.Key == ConsoleKey.Backspace ? password[..Math.Max(0, password.Length - 1)] : char.IsControl(key.KeyChar) ? password : password + key.KeyChar;
    }

    Console.WriteLine();
    return password;
  }

  private static bool IsYes(string answer) => answer.Length > 0 && char.ToLowerInvariant(answer[0]) is 'y' or 'j';

  private string Name(Field field) => field.Section is null ? field.Label.In(language) : $"{field.Section.In(language)}, {field.Label.In(language)}";

  private static string Link(string? page) => page is null ? string.Empty : $"  {Documentation}{page}";

  private static void Error(string text) => Console.Error.WriteLine($"  !  {text}");

  private string Text(string key, params object[] arguments) => catalog.Text(language, key, arguments);
}
