using System.Text.Json;
using Mml.Installer.Commands;

namespace Mml.Installer.Test;

public sealed class ServiceUpdateTests : IDisposable
{
  private readonly TestInstallation installation = new("4.1.0");

  public ServiceUpdateTests() => installation.Commands.Answer = command => command switch
  {
    _ when command.StartsWith("docker ps") => new CommandResult(0, "wekode.mml.db\nwekode.mml.cache\nwekode.mml.mbus\nwekode.mml.proxy\nwekode.mml.reverseproxy\n", string.Empty),
    _ when command.StartsWith("docker inspect") => new CommandResult(0, JsonSerializer.Serialize(new[] { Container("db", "pgvector/pgvector:pg17", "PG_VERSION=17.5-1.pgdg13+1"), Container("cache", "redis:8.10.0", "REDIS_VERSION=8.10.0"), Container("mbus", "rabbitmq:4.4.2", "RABBITMQ_VERSION=4.4.2"), Container("reverseproxy", "nginx:1.31.11", "NGINX_VERSION=1.31.11") }), string.Empty),
    _ when command.Contains("RepoDigests") => new CommandResult(0, "[\"pgvector/pgvector@sha256:old\"]", string.Empty),
    _ => null
  };

  public void Dispose() => installation.Dispose();

  [Fact]
  public async Task NewerVersionsOfAllServicesAreFound()
  {
    Online();
    var updates = (await installation.Images.Find((await installation.Context()).Installation!, default)).ToDictionary(update => update.Service);
    Assert.Equal(["18", "19"], updates["db"].Versions);
    Assert.True(updates["db"].Rebuilt);
    Assert.Equal(["8.14.1", "9.0.1"], updates["cache"].Versions);
    Assert.Empty(updates["mbus"].Versions);
    // 1.32.0 belongs to the stable branch, but the main line is installed.
    Assert.Equal(["1.33.1"], updates["proxy"].Versions);
  }

  [Fact]
  public async Task TestedVersionIsSuggestedAndOthersCanBeChosen()
  {
    Online();
    var plan = await installation.Update.Plan(TestInstallation.Request("update"), await installation.Context(), default);
    var field = plan.Fields.Single(field => field.Key == "version:cache");
    Assert.Equal("true", plan.Values["service:cache"]);
    Assert.Equal(TestData.Catalog.Latest.Images["REDIS_VERSION"], field.Default);
    Assert.Equal([field.Default, "8.14.1", "9.0.1"], field.Options.Select(option => option.Value));

    var context = await installation.Context();
    plan = await installation.Update.Plan(TestInstallation.Request("update", ("version:cache", "9.0.1")), context, default);
    await plan.Steps.Single(step => step.Id == "versions").Run(default);
    Assert.Contains("REDIS_VERSION=9.0.1\n", installation.Read(".env"));
  }

  [Fact]
  public async Task OnlyKnownVersionsAreAccepted()
  {
    Online();
    var plan = await installation.Update.Plan(TestInstallation.Request("update", ("version:cache", "7.0.0")), await installation.Context(), default);
    Assert.Contains("version:cache", plan.Errors.Keys);
  }

  [Fact]
  public async Task WithoutInternetTheTestedVersionsAreOffered()
  {
    var plan = await installation.Update.Plan(TestInstallation.Request("update"), await installation.Context(), default);
    Assert.Single(plan.Fields.Single(field => field.Key == "version:cache").Options);
    Assert.DoesNotContain(plan.Fields, field => field.Key == "version:proxy");
    Assert.Equal(["18"], (await Postgres()).Fields.Single().Options.Select(option => option.Value));
  }

  [Fact]
  public async Task MessageBusIsPreparedForItsUpdate()
  {
    Online();
    installation.Registry.Tags("library/rabbitmq", "4.5.0", "4.4.2");
    var plan = await installation.Update.Plan(TestInstallation.Request("update", ("service:mbus", "true")), await installation.Context(), default);
    var ids = plan.Steps.Select(step => step.Id).ToList();
    Assert.True(ids.IndexOf("flags") > ids.IndexOf("backup") && ids.IndexOf("flags") < ids.IndexOf("versions"));
  }

  [Fact]
  public async Task PostgresIsUpdatedToTheChosenVersion()
  {
    Online();
    File.AppendAllText(Path.Combine(installation.Folder, ".env"), "POSTGRES_IMAGE=pgvector/pgvector:pg17\n");
    var plan = await Postgres();
    Assert.Equal("18", plan.Decided["version"]);
    plan = await Postgres(("version", "19"));
    await plan.Steps.Single(step => step.Id == "version").Run(default);
    Assert.Contains("POSTGRES_IMAGE=pgvector/pgvector:pg19\n", installation.Read(".env"));
  }

  private async Task<Operations.OperationPlan> Postgres(params (string Key, string Value)[] answers)
  {
    if (!installation.Read(".env").Contains("POSTGRES_IMAGE"))
    {
      File.AppendAllText(Path.Combine(installation.Folder, ".env"), "POSTGRES_IMAGE=pgvector/pgvector:pg17\n");
    }

    return await installation.Postgres.Plan(TestInstallation.Request("postgres", answers), await installation.Context(), default);
  }

  private void Online()
  {
    installation.Registry.Tags("pgvector/pgvector", "0.8.7-pg19", "pg19", "pg18", "pg17", "pg17-trixie", "pg16");
    installation.Registry.Answers["/v2/repositories/pgvector/pgvector/tags/pg17"] = """{ "digest": "sha256:new" }""";
    installation.Registry.Tags("library/redis", "9.0.1", "9.0.0", "8.14.1-alpine", "8.14.1", "8.12.2", "8.10.0", "7.4.12", "latest");
    installation.Registry.Tags("library/rabbitmq", "4.4.2", "4.4.2-management", "4.3.9");
    installation.Registry.Tags("library/nginx", "1.33.1", "1.32.0", "1.31.11", "stable");
  }

  private object Container(string name, string image, string version) => new
  {
    Name = $"/wekode.mml.{name}",
    State = new { Status = "running" },
    RestartCount = 0,
    Config = new { Image = image, Env = new[] { "PATH=/usr/bin", version }, Labels = new Dictionary<string, string> { ["com.docker.compose.project"] = "mml", ["com.docker.compose.project.working_dir"] = installation.Folder, ["com.docker.compose.project.environment_file"] = Path.Combine(installation.Folder, ".env") } }
  };
}
