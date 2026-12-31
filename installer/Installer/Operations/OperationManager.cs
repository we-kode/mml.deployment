using System.Text.Json;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Plans and runs operations, one at a time.
/// </summary>
public sealed class OperationManager(IEnumerable<IOperation> operations, InstallationFinder finder, Catalog catalog, HostFiles files, InstallerOptions options, IHostApplicationLifetime lifetime)
{
  private static readonly string[] ReadOnly = ["backup", "logs", "export"];
  private static readonly string[] Harmless = ["backup", "images", "verify"];
  private readonly Dictionary<string, IOperation> operations = operations.ToDictionary(operation => operation.Kind);
  private readonly SemaphoreSlim gate = new(1, 1);
  private readonly Lock sync = new();
  private readonly List<string> log = [];
  private StepState[] steps = [];
  private OperationState? state;

  /// <summary>
  /// The current or last operation.
  /// </summary>
  public OperationState? State
  {
    get
    {
      lock (sync)
      {
        return state is null ? null : state with { Steps = [.. steps], Log = [.. log] };
      }
    }
  }

  /// <summary>
  /// Whether an operation is running.
  /// </summary>
  public bool IsRunning => gate.CurrentCount == 0;

  /// <summary>
  /// The task of the running operation.
  /// </summary>
  public Task Completion { get; private set; } = Task.CompletedTask;

  private string JournalPath => Path.Combine(options.Folder, ".installer", "journal.json");

  /// <summary>
  /// Returns the unfinished operation of an earlier start of the tool.
  /// </summary>
  public Journal? Unfinished => !IsRunning && File.Exists(JournalPath) ? JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath), Catalog.Json) : null;

  /// <summary>
  /// Returns questions and steps of a request without changing anything.
  /// </summary>
  public async Task<OperationPlan> Plan(OperationRequest request, string language, CancellationToken cancellationToken)
  {
    CheckUnfinished(request);
    return (await Prepare(request, null, language, cancellationToken)).Plan;
  }

  /// <summary>
  /// Starts an operation.
  /// </summary>
  public Task Start(OperationRequest request, string language, CancellationToken cancellationToken)
  {
    CheckUnfinished(request);
    return Begin(request, null, language, cancellationToken);
  }

  /// <summary>
  /// Continues the unfinished operation.
  /// </summary>
  /// <param name="answers">Answers, which are not stored, e.g. passwords.</param>
  /// <param name="language">The language of the admin.</param>
  /// <param name="cancellationToken">Cancels the start.</param>
  public Task Resume(IReadOnlyDictionary<string, string> answers, string language, CancellationToken cancellationToken)
  {
    var journal = Unfinished ?? throw new InstallerException("error.nothingUnfinished");
    var request = journal.Request with { Answers = journal.Request.Answers.Concat(answers).GroupBy(answer => answer.Key).ToDictionary(group => group.Key, group => group.Last().Value) };
    return Begin(request, journal, language, cancellationToken);
  }

  /// <summary>
  /// Restores the state before the unfinished operation.
  /// </summary>
  public async Task RollBack(string language, CancellationToken cancellationToken)
  {
    var journal = Unfinished ?? throw new InstallerException("error.nothingUnfinished");
    var backup = journal.Backup ?? throw new InstallerException("error.noBackup");
    var answers = new Dictionary<string, string> { ["rollback"] = "true" };
    if (journal is { Request.Kind: "postgres", From: { } major })
    {
      answers["postgres"] = major;
    }

    var request = new OperationRequest { Kind = "restore", Name = backup, Answers = answers };
    await Begin(request, new Journal { Request = request, Backup = backup }, language, cancellationToken);
  }

  /// <summary>
  /// Forgets the unfinished operation, because the admin solved the problem.
  /// </summary>
  public void Discard()
  {
    if (!IsRunning)
    {
      File.Delete(JournalPath);
    }
  }

  private void CheckUnfinished(OperationRequest request)
  {
    if (!ReadOnly.Contains(request.Kind) && Unfinished is not null)
    {
      throw new InstallerException("error.unfinished");
    }
  }

  private async Task Begin(OperationRequest request, Journal? journal, string language, CancellationToken cancellationToken)
  {
    if (!await gate.WaitAsync(0, cancellationToken))
    {
      throw new InstallerException("error.running");
    }

    FileStream? guard = null;
    try
    {
      guard = LockFolder();
      var (plan, context) = await Prepare(request, journal, language, cancellationToken);
      if (plan.Errors.Count > 0)
      {
        throw new InstallerException("error.answers", string.Join(", ", plan.Errors.Select(error => error.Key.Length > 0 ? $"{error.Key}: {error.Value}" : error.Value)));
      }

      if (plan.Steps.Count == 0)
      {
        throw new InstallerException("error.noChanges");
      }

      var secrets = plan.Fields.Where(field => field.Type == "password").Select(field => field.Key).ToHashSet();
      var progress = (journal ?? new Journal { Request = request }) with { Request = request with { Answers = plan.Decided.Concat(request.Answers.Where(answer => !secrets.Contains(answer.Key))).GroupBy(answer => answer.Key).ToDictionary(group => group.Key, group => group.Last().Value) } };
      var redactor = new Redactor(request.Answers.Where(answer => secrets.Contains(answer.Key)).Select(answer => answer.Value));
      lock (sync)
      {
        log.Clear();
        steps = [.. plan.Steps.Select(step => new StepState(step.Title, progress.Completed.Contains(step.Id) ? "done" : "open", step.Docs))];
        state = new OperationState(request.Kind, "running", [], [], null, false, plan.Notes, []);
      }

      context.Log = text =>
      {
        lock (sync)
        {
          log.Add(redactor.Clean(text));
        }
      };
      Completion = Task.Run(() => Execute(plan, context, progress, redactor, guard), CancellationToken.None);
    }
    catch
    {
      guard?.Dispose();
      gate.Release();
      throw;
    }
  }

  private async Task Execute(OperationPlan plan, OperationContext context, Journal journal, Redactor redactor, FileStream guard)
  {
    var keepsJournal = !ReadOnly.Contains(journal.Request.Kind);
    var index = 0;
    try
    {
      for (; index < plan.Steps.Count; index++)
      {
        var step = plan.Steps[index];
        if (journal.Completed.Contains(step.Id))
        {
          continue;
        }

        SetStep(index, "running");
        if (keepsJournal)
        {
          await Save(journal with { From = context.From, Backup = context.Backup }, CancellationToken.None);
        }

        await step.Run(lifetime.ApplicationStopping);
        journal = journal with { From = context.From, Backup = context.Backup, Completed = [.. journal.Completed, step.Id] };
        if (keepsJournal)
        {
          await Save(journal, CancellationToken.None);
        }

        SetStep(index, "done");
      }

      if (keepsJournal)
      {
        File.Delete(JournalPath);
      }

      SetState(current => current with { Status = "done", Results = [.. context.Results] });
    }
    catch (Exception ex)
    {
      var installed = Redactor.For(context.Installation);
      var message = ex is InstallerException known ? context.Text(known.Key, known.Arguments) : ex is OperationCanceledException ? context.Text("error.stopped") : context.Text("error.unexpected", ex.Message);
      var unchanged = index < plan.Steps.Count && journal.Completed.Append(plan.Steps[index].Id).All(Harmless.Contains);
      if (unchanged)
      {
        File.Delete(JournalPath);
      }

      SetStep(index, "failed");
      SetState(current => current with { Status = "failed", Error = installed.Clean(redactor.Clean(message)), CanRollBack = keepsJournal && !unchanged && context.Backup is not null && journal.Request.Kind != "restore" });
    }
    finally
    {
      await guard.DisposeAsync();
      gate.Release();
    }
  }

  private async Task<(OperationPlan Plan, OperationContext Context)> Prepare(OperationRequest request, Journal? journal, string language, CancellationToken cancellationToken)
  {
    if (!operations.TryGetValue(request.Kind, out var operation))
    {
      throw new InstallerException("error.operation", request.Kind);
    }

    var context = new OperationContext(catalog, language) { Installation = await finder.Find(cancellationToken), From = journal?.From, Backup = journal?.Backup, Resuming = journal is not null };
    return (await operation.Plan(request, context, cancellationToken), context);
  }

  private Task Save(Journal journal, CancellationToken cancellationToken) => files.Write(JournalPath, JsonSerializer.Serialize(journal, Catalog.Json), "0:0", "600", cancellationToken);

  private FileStream LockFolder()
  {
    var folder = Path.Combine(options.Folder, ".installer");
    Directory.CreateDirectory(folder);
    try
    {
      return new FileStream(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    catch (IOException)
    {
      throw new InstallerException("error.running");
    }
  }

  private void SetStep(int index, string status)
  {
    lock (sync)
    {
      steps[index] = steps[index] with { Status = status };
    }
  }

  private void SetState(Func<OperationState, OperationState> change)
  {
    lock (sync)
    {
      state = change(state!);
    }
  }
}
