using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mml.Installer.Commands;
using Mml.Installer.Discovery;
using Mml.Installer.Operations;
using Mml.Installer.Web;

namespace Mml.Installer.Test;

public sealed class WebUiTests : IAsyncLifetime
{
  private readonly TestInstallation installation = new();
  private readonly List<string> codes = [];
  private WebApplication app = null!;
  private HttpClient client = null!;
  private string address = string.Empty;

  public async ValueTask InitializeAsync()
  {
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddSingleton(installation.Certificates).AddSingleton(installation.Images).AddSingleton(new DockerClient(installation.Commands)).AddSingleton<StorageCleaner>().AddSingleton(TestData.Catalog).AddSingleton(installation.Options).AddSingleton(installation.Files).AddSingleton(installation.Finder).AddSingleton<OperationManager>()
      .AddSingleton<IOperation>(installation.Settings).AddSingleton<ICommandRunner>(installation.Commands);
    app = builder.Build();
    var access = new AccessCode(codes.Add);
    access.Renew();
    WebUi.Map(app, access);
    await app.StartAsync();
    address = app.Urls.First();
    client = new HttpClient { BaseAddress = new Uri(address) };
    client.DefaultRequestHeaders.Add("Origin", address);
  }

  public async ValueTask DisposeAsync()
  {
    client.Dispose();
    await app.DisposeAsync();
    installation.Dispose();
  }

  [Fact]
  public async Task EverythingNeedsASession()
  {
    foreach (var path in new[] { "overview", "operation", "updates", "storage", "backups/2026-01-01-100000", "exports/records-1.csv" })
    {
      Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/{path}")).StatusCode);
    }

    foreach (var path in new[] { "plan", "run", "resume", "rollback", "discard", "certificate", "storage/remove", "finish" })
    {
      Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"/api/{path}", new { kind = "settings" })).StatusCode);
    }
  }

  [Fact]
  public async Task CodeOpensOneSessionOnce()
  {
    var code = codes[0];
    Assert.Equal(HttpStatusCode.NoContent, await Login(code));
    Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/overview")).StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, await Login(code));
    Assert.Equal(2, codes.Count);
  }

  [Fact]
  public async Task CodeIsReplacedAfterFiveAttempts()
  {
    for (var attempt = 0; attempt < 5; attempt++)
    {
      Assert.Equal(HttpStatusCode.Unauthorized, await Login("WRONG"));
    }

    Assert.Equal(HttpStatusCode.Unauthorized, await Login(codes[0]));
    Assert.Equal(HttpStatusCode.NoContent, await Login(codes[1]));
  }

  [Theory]
  [InlineData("Host", "evil.example.com")]
  [InlineData("Origin", "http://evil.example.com")]
  [InlineData("X-Forwarded-For", "8.8.8.8")]
  public async Task ForeignRequestsAreRefused(string header, string value)
  {
    using var request = new HttpRequestMessage(HttpMethod.Post, $"{address}/api/session") { Content = JsonContent.Create(new { code = codes[0] }) };
    if (header == "Origin")
    {
      client.DefaultRequestHeaders.Remove("Origin");
    }

    request.Headers.TryAddWithoutValidation(header, value);
    Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
  }

  [Theory]
  [InlineData("..%2F.env")]
  [InlineData(".env")]
  [InlineData("records-..csv")]
  public async Task OnlyExportsCanBeDownloaded(string name)
  {
    await Login(codes[0]);
    Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/exports/{name}")).StatusCode);
  }

  [Fact]
  public async Task UnexpectedErrorsAreExplained()
  {
    await Login(codes[0]);
    installation.Commands.Answer = _ => throw new InvalidOperationException("broken");
    var response = await client.PostAsJsonAsync("/api/plan", new { kind = "settings" });
    Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    Assert.Contains("Unexpected error: broken", await response.Content.ReadAsStringAsync());
  }

  [Fact]
  public async Task BackupCanBeDownloaded()
  {
    await Login(codes[0]);
    var folder = Directory.CreateDirectory(Path.Combine(installation.Folder, "backups/2026-01-01-100000")).FullName;
    var backup = new BackupInfo("2026-01-01-100000", DateTime.UtcNow, "4.1.0", "4.1.0", 17, installation.Folder, new Dictionary<string, string>(), true);
    await File.WriteAllTextAsync(Path.Combine(folder, "backup.json"), JsonSerializer.Serialize(backup, Data.Catalog.Json));
    using var archive = new ZipArchive(await client.GetStreamAsync("/api/backups/2026-01-01-100000"));
    Assert.Single(archive.Entries);
    Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/api/backups/..%2F.env")).StatusCode);
  }

  [Fact]
  public async Task PlanContainsNoSecrets()
  {
    await Login(codes[0]);
    var text = await (await client.PostAsJsonAsync("/api/plan", new { kind = "settings" })).Content.ReadAsStringAsync();
    Assert.Contains("https://old.example.com/", text);
    Assert.DoesNotContain("-secret", text);
    Assert.DoesNotContain("admin-key-1", text);
  }

  [Theory]
  [InlineData("192.168.1.10", true)]
  [InlineData("172.17.0.1", true)]
  [InlineData("::ffff:10.0.0.1", true)]
  [InlineData("fd00::1", true)]
  [InlineData("fe80::1%3", true)]
  [InlineData("127.0.0.1", true)]
  [InlineData("8.8.8.8", false)]
  [InlineData("172.32.0.1", false)]
  [InlineData("2001:db8::1", false)]
  public void OnlyLocalAddressesAreAllowed(string value, bool expected) => Assert.Equal(expected, LocalNetwork.Contains(IPAddress.Parse(value)));

  private async Task<HttpStatusCode> Login(string code) => (await client.PostAsJsonAsync("/api/session", new { code })).StatusCode;
}
