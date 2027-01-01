using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Mml.Installer.Data;
using Mml.Installer.Discovery;
using Mml.Installer.Operations;

namespace Mml.Installer.Web;

/// <summary>
/// Serves the web UI for a short time.
/// </summary>
public static partial class WebUi
{
  private const string Cookie = "mml-installer";
  private static readonly string[] Safe = ["GET", "HEAD"];
  private static DateTime lastActivity = DateTime.UtcNow;

  /// <summary>
  /// Adds the checks and endpoints.
  /// </summary>
  public static void Map(WebApplication app, AccessCode access)
  {
    app.Use(async (context, next) =>
    {
      var request = context.Request;
      var origin = request.Headers.Origin.ToString();
      if (!LocalNetwork.Contains(context.Connection.RemoteIpAddress) || !LocalNetwork.IsOwnHost(request.Host.Host) || request.Headers.ContainsKey("X-Forwarded-For")
        || (!Safe.Contains(request.Method) && origin != $"{request.Scheme}://{request.Host}"))
      {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
      }

      var headers = context.Response.Headers;
      headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
      headers.XContentTypeOptions = "nosniff";
      headers["Referrer-Policy"] = "no-referrer";
      headers.CacheControl = "no-store";
      try
      {
        await next();
      }
      catch (InstallerException ex)
      {
        var catalog = context.RequestServices.GetRequiredService<Catalog>();
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = catalog.Text(Language(context, catalog), ex.Key, ex.Arguments) });
      }
      catch (Exception ex) when (ex is not (OperationCanceledException or BadHttpRequestException) && !context.Response.HasStarted)
      {
        var catalog = context.RequestServices.GetRequiredService<Catalog>();
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(WebUi)).LogError(ex, "{Path}", request.Path);
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new { error = catalog.Text(Language(context, catalog), "error.unexpected", ex.Message) });
      }
    });
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapGet("/api/texts/{language}", (string language, Catalog catalog) => catalog.Texts.TryGetValue(language, out var texts) ? Results.Ok(texts) : Results.NotFound());
    app.MapPost("/api/session", (SessionRequest request, HttpContext context) =>
    {
      if (access.Open(request.Code ?? string.Empty) is not { } session)
      {
        return Results.Unauthorized();
      }

      lastActivity = DateTime.UtcNow;
      context.Response.Cookies.Append(Cookie, session, new CookieOptions { HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/" });
      return Results.NoContent();
    });

    var api = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
    {
      if (!access.IsValid(context.HttpContext.Request.Cookies[Cookie]))
      {
        return Results.Unauthorized();
      }

      lastActivity = DateTime.UtcNow;
      return await next(context);
    });
    api.MapGet("/overview", Overview);
    api.MapGet("/operation", (OperationManager manager) => manager.State is { } state ? Results.Ok(state) : Results.NoContent());
    api.MapPost("/plan", async (OperationRequest request, HttpContext context, OperationManager manager, Catalog catalog) => await manager.Plan(request, Language(context, catalog), context.RequestAborted));
    api.MapPost("/run", async (OperationRequest request, HttpContext context, OperationManager manager, Catalog catalog) => await manager.Start(request, Language(context, catalog), context.RequestAborted));
    api.MapPost("/resume", async (Dictionary<string, string> answers, HttpContext context, OperationManager manager, Catalog catalog) => await manager.Resume(answers, Language(context, catalog), context.RequestAborted));
    api.MapPost("/rollback", async (HttpContext context, OperationManager manager, Catalog catalog) => await manager.RollBack(Language(context, catalog), context.RequestAborted));
    api.MapPost("/discard", (OperationManager manager) => manager.Discard());
    api.MapGet("/exports/{name}", async (string name, InstallationFinder finder) =>
    {
      var installation = await finder.Find();
      var path = installation is null || !ExportName().IsMatch(name) ? null : Path.Combine(installation.ExportFolder, name);
      return path is not null && File.Exists(path) ? Results.File(path, "application/octet-stream", name) : Results.NotFound();
    });
    api.MapGet("/updates", async (HttpContext context, InstallationFinder finder, ImageVersions images, Catalog catalog) =>
      await finder.Find(context.RequestAborted) is not { Manageable: true } installation ? [] : (await images.Find(installation, context.RequestAborted)).Select(update => new { update.Service, update.Versions, update.Rebuilt, update.Checked, Tested = Services.VersionVariables.GetValueOrDefault(update.Service) is { } variable ? catalog.Latest.Images.GetValueOrDefault(variable) : catalog.Latest.PostgresMajor.ToString() }));
    api.MapGet("/backups/{name}", async (string name, HttpContext context, InstallationFinder finder) =>
    {
      var installation = await finder.Find(context.RequestAborted) ?? throw new InstallerException("error.notInstalled");
      var backup = BackupStore.Get(installation, name);
      // The end of every entry of a zip archive is written synchronously.
      context.Features.GetRequiredFeature<IHttpBodyControlFeature>().AllowSynchronousIO = true;
      return Results.Stream(output => StorageCleaner.Archive(installation, backup, output, context.RequestAborted), "application/zip", $"mml-backup-{backup.Name}.zip");
    });
    api.MapGet("/storage", async (HttpContext context, InstallationFinder finder, StorageCleaner cleaner, OperationManager manager) =>
      await finder.Find(context.RequestAborted) is { } installation ? await cleaner.List(installation, manager.Unfinished, context.RequestAborted) : []);
    api.MapPost("/storage/remove", async (CleanupRequest request, HttpContext context, InstallationFinder finder, StorageCleaner cleaner, OperationManager manager) =>
    {
      if (manager.IsRunning)
      {
        throw new InstallerException("error.running");
      }

      var installation = await finder.Find(context.RequestAborted) ?? throw new InstallerException("error.notInstalled");
      await cleaner.Remove(installation, manager.Unfinished, request.Ids ?? [], CancellationToken.None);
    });
    api.MapPost("/certificate", async (CertificateUpload request, HttpContext context, CertificateStore certificates, OperationManager manager, InstallationFinder finder) =>
    {
      if (manager.IsRunning)
      {
        throw new InstallerException("error.running");
      }

      var folder = await finder.Find(context.RequestAborted) is { Manageable: true } installation ? installation.PathOf("VOL_CERTS", "./certs") : null;
      return new { Name = await certificates.Import(request.Certificate ?? string.Empty, request.Key ?? string.Empty, folder, context.RequestAborted) };
    });
    api.MapPost("/finish", (OperationManager manager, IHostApplicationLifetime lifetime) =>
    {
      if (manager.IsRunning)
      {
        throw new InstallerException("error.running");
      }

      _ = Task.Delay(500).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
    });
  }

  /// <summary>
  /// Ends the web UI after some time without activity. A running operation is always finished.
  /// </summary>
  public static async Task EndWhenIdle(WebApplication app, TimeSpan idleTime)
  {
    var manager = app.Services.GetRequiredService<OperationManager>();
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
    while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
    {
      if (manager.IsRunning)
      {
        lastActivity = DateTime.UtcNow;
      }
      else if (DateTime.UtcNow - lastActivity > idleTime)
      {
        app.Lifetime.StopApplication();
        return;
      }
    }
  }

  private static async Task<IResult> Overview(HttpContext context, InstallationFinder finder, OperationManager manager, Catalog catalog, InstallerOptions options)
  {
    var language = Language(context, catalog);
    var installation = await finder.Find(context.RequestAborted);
    var unfinished = manager.Unfinished;
    var missing = unfinished is null ? [] : catalog.Install.Where(field => unfinished.Request.Kind == "install" && field.Type == "password" && field.Required);
    var version = installation?.Version;
    var drive = new DriveInfo(options.Folder);
    return Results.Ok(new
    {
      Installed = installation is not null,
      Manageable = installation?.Manageable ?? false,
      Folder = installation?.Folder ?? options.Folder,
      Instance = installation?.Env.Get("INSTANCE"),
      Version = version?.ToString(),
      Latest = catalog.Latest.Version,
      UpdateAvailable = version is not null && version < Version.Parse(catalog.Latest.Version),
      PostgresMajor = installation?.PostgresMajor,
      LatestPostgresMajor = catalog.Latest.PostgresMajor,
      Services = installation?.Services ?? [],
      Backups = installation is null ? [] : BackupStore.List(installation),
      Pages = installation?.Supports(PagesOperation.From) ?? false,
      Guides = catalog.Guides.Where(guide => installation?.Supports(guide.From) ?? false).Select(guide => new { guide.Id, Title = guide.Title.In(language), Text = guide.Text.In(language), guide.Docs }),
      Unfinished = unfinished is null ? null : new { unfinished.Request.Kind, CanRollBack = unfinished.Backup is not null, Fields = missing },
      Running = manager.IsRunning,
      FreeBytes = drive.AvailableFreeSpace,
      TotalBytes = drive.TotalSize
    });
  }

  private static string Language(HttpContext context, Catalog catalog) => context.Request.Headers["X-Language"].ToString() is var language && catalog.Texts.ContainsKey(language) ? language : "en";

  [GeneratedRegex(@"^(records|logs)-[0-9\-]+\.(csv|zip)$")]
  private static partial Regex ExportName();
}
