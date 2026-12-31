using System.Net;
using Mml.Installer;
using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;
using Mml.Installer.Operations;
using Mml.Installer.Terminal;
using Mml.Installer.Web;

var data = Environment.GetEnvironmentVariable("MML_DATA") ?? "/app/data";
var catalog = new Catalog(data, Environment.GetEnvironmentVariable("MML_TEMPLATES") ?? "/app/templates");
var language = "en";
try
{
  var arguments = Arguments.Parse(args, Console.In);
  language = arguments.Language;
  if (arguments.Command == "probe")
  {
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    using var response = await client.GetAsync(arguments.Name);
    // Identity answers with 401 without an app key, which shows as well that it is reachable.
    return response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized ? 0 : throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
  }

  var options = InstallerOptions.FromEnvironment() with { Port = arguments.Port, LocalOnly = arguments.Local };
  var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
  builder.Logging.SetMinimumLevel(LogLevel.Warning);
  // Through an SSH tunnel the connection is already encrypted, a warning of the browser would only confuse.
  using var certificate = options.LocalOnly || arguments.Command != "ui" ? null : TemporaryCertificate.Create(LocalNetwork.Addresses());
  builder.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(kestrel =>
  {
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 1_000_000;
    kestrel.Listen(options.LocalOnly ? IPAddress.Loopback : IPAddress.Any, options.Port, listen =>
    {
      if (certificate is not null)
      {
        listen.UseHttps(certificate);
      }
    });
  });
  builder.Services.AddSingleton(options).AddSingleton(catalog).AddSingleton<ICommandRunner, CommandRunner>().AddSingleton<DockerClient>().AddSingleton<InstallationFinder>()
    .AddSingleton<DatabaseClient>().AddSingleton<HostFiles>().AddSingleton<HealthCheck>().AddSingleton<BackupStore>().AddSingleton<CredentialStore>().AddSingleton<CertificateStore>().AddSingleton<InformationPages>().AddSingleton<StorageCleaner>().AddSingleton<RecordFolder>().AddSingleton(_ => new HttpClient()).AddSingleton<ImageVersions>().AddSingleton<StepExecutor>().AddSingleton<DeploymentFiles>()
    .AddSingleton<OperationManager>().AddSingleton<TerminalUi>()
    .AddSingleton<IOperation, InstallOperation>().AddSingleton<IOperation, UpdateOperation>().AddSingleton<IOperation, SettingsOperation>().AddSingleton<IOperation, GuideOperation>()
    .AddSingleton<IOperation, PasswordOperation>().AddSingleton<IOperation, PagesOperation>().AddSingleton<IOperation, CleanupOperation>().AddSingleton<IOperation, BackupOperation>().AddSingleton<IOperation, RestoreOperation>().AddSingleton<IOperation, PostgresOperation>().AddSingleton<IOperation, ExportOperation>().AddSingleton<IOperation, LogsOperation>();
  await using var app = builder.Build();
  if (arguments.Command != "ui")
  {
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
      e.Cancel = true;
      app.Lifetime.StopApplication();
      stop.Cancel();
    };
    return await app.Services.GetRequiredService<TerminalUi>().Run(arguments, stop.Token);
  }

  var access = new AccessCode(code => Console.WriteLine(catalog.Text(language, "web.code", code)));
  WebUi.Map(app, access);
  await app.StartAsync();
  foreach (var address in options.LocalOnly ? ["127.0.0.1"] : LocalNetwork.Addresses())
  {
    Console.WriteLine(catalog.Text(language, "web.address", $"{(certificate is null ? "http" : "https")}://{address}:{options.Port}"));
  }

  if (certificate is not null)
  {
    Console.WriteLine(catalog.Text(language, "web.certificate", TemporaryCertificate.Fingerprint(certificate)));
  }

  access.Renew();
  Console.WriteLine(catalog.Text(language, "web.end", options.IdleTime.TotalMinutes));
  _ = WebUi.EndWhenIdle(app, options.IdleTime);
  await app.WaitForShutdownAsync();
  await app.Services.GetRequiredService<OperationManager>().Completion;
  return 0;
}
catch (InstallerException ex)
{
  Console.Error.WriteLine(catalog.Text(language, ex.Key, ex.Arguments));
  return ex.Key is "error.argument" or "error.answers" ? 2 : 1;
}
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
{
  Console.Error.WriteLine(ex.InnerException?.Message ?? ex.Message);
  return 1;
}
