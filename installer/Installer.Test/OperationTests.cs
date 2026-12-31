using Mml.Installer.Commands;
using Mml.Installer.Operations;

namespace Mml.Installer.Test;

public sealed class OperationTests : IDisposable
{
  private readonly TestInstallation installation = new();

  public void Dispose() => installation.Dispose();

  [Fact]
  public async Task UpdateAsksForChangedFilesOnly()
  {
    var plan = await installation.Update.Plan(TestInstallation.Request("update"), await installation.Context(), default);

    var field = Assert.Single(plan.Fields, field => field.Group == "files" && field.Type == "choice");
    Assert.Equal("file:reverse-proxy/default.conf.template", field.Key);
    Assert.Contains(field.Key, plan.Errors.Keys);
  }

  [Fact]
  public async Task ApplicationsAreUpdatedTogether()
  {
    var plan = await installation.Update.Plan(TestInstallation.Request("update", ("service:identity", "false")), await installation.Context(), default);
    Assert.Contains("service:identity", plan.Errors.Keys);
  }

  [Fact]
  public async Task SingleServiceDoesNotStopTheOthers()
  {
    var request = TestInstallation.Request("update", ("service:identity", "false"), ("service:media", "false"), ("service:cache", "true"));
    var plan = await installation.Update.Plan(request, await installation.Context(), default);
    Assert.Empty(plan.Errors);
    Assert.Equal(["images", "backup", "versions", "start", "check"], plan.Steps.Select(step => step.Id));
  }

  [Fact]
  public async Task UpdateRunsStepsInASafeOrder()
  {
    var plan = await UpdatePlan(await installation.Context());
    var ids = plan.Steps.Select(step => step.Id).ToList();
    Assert.Equal(["images", "backup", "stop"], ids[..3]);
    Assert.True(ids.IndexOf("checks/queue") < ids.IndexOf("stop-media"));
    Assert.True(ids.IndexOf("database/vector") < ids.IndexOf("start"));
    Assert.True(ids.IndexOf("check") < ids.IndexOf("after/livestream-urls"));
    Assert.DoesNotContain("changes/livestreams", ids);
  }

  [Fact]
  public async Task ChangesCanBeRepeated()
  {
    var context = await installation.Context();
    var plan = await UpdatePlan(context);
    var steps = plan.Steps.Where(step => step.Id.StartsWith("changes/postgres") || step.Id is "changes/upload-limit" or "versions" or "files").ToList();
    foreach (var step in steps.Concat(steps))
    {
      await step.Run(default);
    }

    var env = installation.Read(".env");
    Assert.Contains("POSTGRES_IMAGE=pgvector/pgvector:pg17\n", env);
    Assert.Contains("IDENTITY_VERSION=4.1.0\n", env);
    Assert.Contains("OWN_VALUE=1\n", env);
    Assert.DoesNotContain("POSTRES_VERSION", env);
    Assert.DoesNotContain("FILE_UPLOAD_LIMIT", env);
    Assert.Equal(TestData.Catalog.Template("reverse-proxy/default.conf.template"), installation.Read("proxy/default.conf.template"));
  }

  [Fact]
  public async Task VersionIsRememberedUntilTheServicesChange()
  {
    var found = (await installation.Context()).Installation!;
    found.Remember("4.0.9");
    Assert.Equal(new Version(4, 0, 9), found.Version);
    found.Env.Set("MEDIA_VERSION", "4.0.3");
    Assert.Equal(new Version(4, 0, 2), found.Version);
  }

  [Fact]
  public async Task KeptFilesAreNotChanged()
  {
    var plan = await UpdatePlan(await installation.Context(), "keep");
    await plan.Steps.Single(step => step.Id == "files").Run(default);
    Assert.Equal("limit_req_zone changed;", installation.Read("proxy/default.conf.template"));
  }

  [Theory]
  [InlineData("3.0.0", "error.tooOld")]
  [InlineData("latest", "error.version")]
  public async Task UnsupportedVersionsAreRefused(string version, string error)
  {
    using var old = new TestInstallation(version);
    var context = await old.Context();
    var exception = await Assert.ThrowsAsync<InstallerException>(() => old.Update.Plan(TestInstallation.Request("update"), context, default));
    Assert.Equal(error, exception.Key);
  }

  [Fact]
  public async Task SettingsChangeAllTargetsAndRestartAffectedServices()
  {
    var request = TestInstallation.Request("settings", ("issuer", "https://new.example.com/"), ("maxCoverSize", "9"));
    var context = await installation.Context();
    var plan = await installation.Settings.Plan(request, context, default);
    Assert.Equal(["backup", "set/issuer", "set/maxCoverSize", "start", "check"], plan.Steps.Select(step => step.Id));

    foreach (var step in plan.Steps.Where(step => step.Id.StartsWith("set/") || step.Id == "start"))
    {
      await step.Run(default);
    }

    Assert.Contains("https://new.example.com/", installation.Read("identity/appsettings.json"));
    Assert.Contains("https://new.example.com/", installation.Read("media/appsettings.json"));
    Assert.Contains("\"MaxCoverSizeMb\": 9", installation.Read("media/appsettings.json"));
    Assert.EndsWith("--force-recreate wekode.mml.identity wekode.mml.media", installation.Commands.Commands[^1]);
  }

  [Fact]
  public async Task PasswordsInConfigurationFilesAreHiddenAndKept()
  {
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings"), await installation.Context(), default);
    Assert.Equal("# requirepass old\nrequirepass ********\nappendonly no", plan.Values["redisConfig"]);

    plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("redisConfig", "requirepass ********\nappendonly yes")), await installation.Context(), default);
    Assert.DoesNotContain(plan.Steps, step => step.Title.Contains("appendonly"));
    await plan.Steps.Single(step => step.Id == "set/redisConfig").Run(default);
    Assert.Equal("requirepass cache-secret\nappendonly yes\n", installation.Read("cache/redis.conf"));
  }

  [Fact]
  public async Task OwnComposeFileIsCreatedAndRemoved()
  {
    foreach (var content in new[] { "services: {}", string.Empty })
    {
      var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("override", content)), await installation.Context(), default);
      await plan.Steps.Single(step => step.Id == "set/override").Run(default);
      Assert.Equal(content.Length > 0, File.Exists(Path.Combine(installation.Folder, "docker-compose.override.yml")));
    }
  }

  [Fact]
  public async Task InvalidComposeFileIsRefusedBeforeItIsStored()
  {
    installation.Commands.Answer = command => command.Contains("draft.override.yml") ? new CommandResult(1, string.Empty, "yaml: line 2") : null;
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("override", "services: [broken")), await installation.Context(), default);
    Assert.Contains("yaml: line 2", plan.Errors["override"]);
    Assert.False(File.Exists(Path.Combine(installation.Folder, ".installer/draft.override.yml")));
  }

  [Fact]
  public async Task SecretsOfAppsettingsAreHiddenAndKept()
  {
    var context = await installation.Context();
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings"), context, default);
    var shown = plan.Values["identityAppsettings"];
    Assert.DoesNotContain("-secret", shown);
    Assert.DoesNotContain("admin-key-1", shown);
    Assert.Contains("User Id=identity;Password=********;", shown);

    // A single value and the whole file are changed at the same time.
    var request = TestInstallation.Request("settings", ("identityAppsettings", shown.Replace("cache:6379", "cache:6380")), ("refreshLifetime", "50"));
    plan = await installation.Settings.Plan(request, context, default);
    Assert.DoesNotContain("identityAppsettings", plan.Errors.Keys);
    foreach (var step in plan.Steps.Where(step => step.Id.StartsWith("set/")))
    {
      await step.Run(default);
    }

    var settings = (await installation.Context()).Installation!.ReadAppSettings("identity");
    Assert.Equal("admin-key-1", settings.Get("ADMIN_APP_KEY"));
    Assert.Equal("cache:6380,password=cache-secret,ssl=false", settings.Get("ConnectionStrings:DistributedCache"));
    Assert.Equal("Server=db;Database=identity;User Id=identity;Password=identity-secret;", settings.Get("ConnectionStrings:IdentityConnection"));
    Assert.Equal("50", settings.Get("OpenId:RefreshTokenLifetimeMinutes"));
  }

  [Theory]
  [InlineData("{ broken")]
  [InlineData("[]")]
  [InlineData("{ \"New\": { \"Password\": \"********\" } }")]
  public async Task InvalidAppsettingsAreRefused(string content)
  {
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("mediaAppsettings", content)), await installation.Context(), default);
    Assert.Contains("mediaAppsettings", plan.Errors.Keys);
  }

  [Theory]
  [InlineData("copy", new[] { "backup", "records/stop", "records/copy", "records/check", "set/VOL_RECORDS", "start", "check" })]
  [InlineData("done", new[] { "backup", "records/stop", "records/check", "set/VOL_RECORDS", "start", "check" })]
  public async Task RecordsAreInTheNewFolderBeforeItIsUsed(string mode, string[] steps)
  {
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("VOL_RECORDS", "/mnt/records"), ("recordsMode", mode)), await installation.Context(), default);
    Assert.Equal(steps, plan.Steps.Select(step => step.Id));
  }

  [Fact]
  public async Task MissingRecordsStopTheChange()
  {
    installation.Commands.Answer = command => command.Contains("comm -23") ? new CommandResult(3, "2\n", string.Empty) : null;
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("VOL_RECORDS", "/mnt/records"), ("recordsMode", "done")), await installation.Context(), default);
    var exception = await Assert.ThrowsAsync<InstallerException>(() => plan.Steps.Single(step => step.Id == "records/check").Run(default));
    Assert.Equal("records.missing", exception.Key);
  }

  [Theory]
  [InlineData("./media/records/new")]
  [InlineData("./media")]
  public async Task RecordsCanNotBeMovedIntoThemselves(string folder)
  {
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("VOL_RECORDS", folder)), await installation.Context(), default);
    Assert.Contains("VOL_RECORDS", plan.Errors.Keys);
  }

  [Fact]
  public async Task ListsStayLists()
  {
    using var latest = new TestInstallation("4.1.0");
    File.AppendAllText(Path.Combine(latest.Folder, ".env"), "COMPOSE_PROFILES=livestreams\nLIVESTREAM_HOSTS=192.168.1.2\nCERT_NAME=test\n");
    var plan = await latest.Settings.Plan(TestInstallation.Request("settings", ("liveAllowed", "a.example.com, b.example.com")), await latest.Context(), default);
    Assert.Empty(plan.Errors);
    await plan.Steps.Single(step => step.Id == "set/liveAllowed").Run(default);
    Assert.Equal("a.example.com, b.example.com", (await latest.Context()).Installation!.ReadAppSettings("media").Get("Livestreams:AllowedHosts"));
    Assert.Contains("\"AllowedHosts\": [", latest.Read("media/appsettings.json"));
  }

  [Fact]
  public async Task AppKeysAreChangedButNeverShown()
  {
    const string key = "11111111-2222-3333-4444-555555555555";
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("adminAppKey", key)), await installation.Context(), default);
    Assert.Equal(string.Empty, plan.Values["adminAppKey"]);
    Assert.DoesNotContain(plan.Steps, step => step.Title.Contains(key));
    await plan.Steps.Single(step => step.Id == "set/adminAppKey").Run(default);
    Assert.Contains(key, installation.Read("identity/appsettings.json"));
    Assert.Contains(key, installation.Read("media/appsettings.json"));
  }

  [Fact]
  public async Task CombinedFilesAreStored()
  {
    var file = "reverse-proxy/default.conf.template";
    var plan = await installation.Update.Plan(TestInstallation.Request("update", ($"file:{file}", "edit"), ($"content:{file}", "combined\r\nlines")), await installation.Context(), default);
    Assert.Empty(plan.Errors);
    await plan.Steps.Single(step => step.Id == "files").Run(default);
    Assert.Equal("combined\nlines\n", installation.Read("proxy/default.conf.template"));
  }

  [Fact]
  public async Task InterruptedSettingsAreFinished()
  {
    var request = TestInstallation.Request("settings", ("maxCoverSize", "8"));
    Assert.Empty((await installation.Settings.Plan(request, await installation.Context(), default)).Steps);
    Assert.Contains("start", (await installation.Settings.Plan(request, await installation.Context(true), default)).Steps.Select(step => step.Id));
  }

  [Fact]
  public async Task InstanceNameCanNotBeChanged()
  {
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", ("INSTANCE", "other")), await installation.Context(), default);
    Assert.Empty(plan.Steps);
  }

  [Theory]
  [InlineData("SSL_PORT", "5050\nX=1")]
  [InlineData("issuer", "http://insecure.example.com/")]
  [InlineData("PROXY_TLS", "maybe")]
  public async Task InvalidSettingsAreRefused(string key, string value)
  {
    var plan = await installation.Settings.Plan(TestInstallation.Request("settings", (key, value)), await installation.Context(), default);
    Assert.Contains(key, plan.Errors.Keys);
  }

  [Fact]
  public async Task OnlyFeaturesOfTheInstalledVersionAreOffered()
  {
    using var latest = new TestInstallation("4.1.0");
    var request = TestInstallation.Request("settings", ("BACKUP_PATH", "/mnt/a:/etc"));
    Assert.DoesNotContain((await installation.Settings.Plan(request, await installation.Context(), default)).Fields, field => field.Key == "BACKUP_PATH");
    Assert.Contains("BACKUP_PATH", (await latest.Settings.Plan(request, await latest.Context(), default)).Errors.Keys);

    var context = await installation.Context();
    var guide = TestInstallation.Request("guide") with { Name = "automatic-certificate" };
    Assert.Equal("error.needsVersion", (await Assert.ThrowsAsync<InstallerException>(() => installation.Guide.Plan(guide, context, default))).Key);
    Assert.Equal("error.needsVersion", (await Assert.ThrowsAsync<InstallerException>(() => installation.Pages.Plan(TestInstallation.Request("pages"), context, default))).Key);
    Assert.Contains("automatic-certificate/domain", (await latest.Guide.Plan(guide, await latest.Context(), default)).Steps.Select(step => step.Id));
  }

  [Theory]
  [InlineData("[warn] 81#81: urn:ietf:params:acme:error:dns: no such host while updating certificate, acme issuer: \"mml\"", "urn:ietf:params:acme:error:dns: no such host")]
  [InlineData("[warn] 50#50: directory update failed (Server Failure) while creating account, acme issuer \"mml\"", "directory update failed (Server Failure)")]
  public async Task ReasonOfAMissingCertificateIsShown(string line, string reason)
  {
    var context = await installation.Context();
    context.Installation!.Env.Set("ACME_DOMAIN", "mml.example.com");
    context.Installation.Env.Set("SSL_PORT", "1");
    Directory.CreateDirectory(Path.Combine(installation.Folder, "reverse-proxy/logs"));
    File.WriteAllText(Path.Combine(installation.Folder, "reverse-proxy/logs/error.log"), $"2026/12/31 09:56:23 {line}\n2026/12/31 09:59:12 [error] 55#55: *87 cannot load certificate\n");
    var health = new HealthCheck(installation.Finder, new DockerClient(installation.Commands)) { CertificateTimeout = TimeSpan.FromMilliseconds(1) };
    var exception = await Assert.ThrowsAsync<InstallerException>(() => health.WaitForCertificate(context, default));
    Assert.Equal(["mml.example.com", reason], exception.Arguments);
  }

  [Fact]
  public async Task InstallIsRefusedNextToAnInstallation()
  {
    var context = await installation.Context();
    var exception = await Assert.ThrowsAsync<InstallerException>(() => installation.Install.Plan(TestInstallation.Request("install"), context, default));
    Assert.Equal("error.alreadyInstalled", exception.Key);
  }

  [Fact]
  public async Task GuideChecksTheDomainBeforeItIsUsed()
  {
    var request = TestInstallation.Request("guide", ("domain", "new.example.com"), ("proxy", "192.168.1.5"), ("httpPort", "192.168.1.2:5080"));
    var plan = await installation.Guide.Plan(request, await installation.Context(), default);
    var ids = plan.Steps.Select(step => step.Id).ToList();
    Assert.Empty(plan.Errors);
    Assert.True(ids.IndexOf("move-domain/reachable") < ids.IndexOf("move-domain/issuer-identity"));
  }

  [Fact]
  public async Task LogsContainNoSecrets()
  {
    var redactor = Redactor.For((await installation.Context()).Installation);
    var clean = redactor.Clean("root-secret identity-secret media-secret admin-key-1 password=other normal");
    Assert.Equal("*** *** *** *** password=*** normal", clean);
  }

  private Task<OperationPlan> UpdatePlan(OperationContext context, string file = "replace") =>
    installation.Update.Plan(TestInstallation.Request("update", ("file:reverse-proxy/default.conf.template", file)), context, default);
}
