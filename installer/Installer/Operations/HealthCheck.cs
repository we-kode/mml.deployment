using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Checks that the backend works.
/// </summary>
public sealed partial class HealthCheck(InstallationFinder finder, DockerClient docker)
{
  /// <summary>
  /// The time the services have to start, including their database migrations.
  /// </summary>
  public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

  /// <summary>
  /// The time an authority has to issue the certificate.
  /// </summary>
  public TimeSpan CertificateTimeout { get; init; } = TimeSpan.FromMinutes(3);

  /// <summary>
  /// Waits until all services run and answer through the reverse proxy.
  /// </summary>
  public async Task Wait(OperationContext context, CancellationToken cancellationToken)
  {
    await WaitForCertificate(context, cancellationToken);
    var end = DateTime.UtcNow + Timeout;
    var stable = 0;
    var last = string.Empty;
    while (true)
    {
      context.Installation = await finder.Find(cancellationToken) ?? throw new InstallerException("error.notInstalled");
      var installation = context.Installation;
      var waiting = installation.Services.Where(service => !service.Ready).ToList();
      var problem = waiting.Count > 0 ? context.Text("check.services", string.Join(", ", waiting.Select(service => context.Text($"service.{service.Name}")))) : await Problem(installation, context, cancellationToken);
      if (problem is null)
      {
        if (++stable >= 3)
        {
          return;
        }
      }
      else
      {
        stable = 0;
        if (problem != last)
        {
          context.Log(problem);
          last = problem;
        }

        if (DateTime.UtcNow > end || waiting.Any(service => service.Restarts >= 5))
        {
          await LogFailure(waiting.FirstOrDefault()?.Name ?? "identity", context, cancellationToken);
          throw new InstallerException("error.notReady", problem);
        }
      }

      await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }
  }

  private static async Task<string?> Problem(Installation installation, OperationContext context, CancellationToken cancellationToken)
  {
    var settings = installation.ReadAppSettings("identity");
    var issuer = settings.Get("OpenId:Issuer") ?? string.Empty;
    var appKey = settings.Get("ADMIN_APP_KEY") ?? string.Empty;
    var (status, text) = await Request(installation, issuer, appKey, "/.well-known/openid-configuration", cancellationToken);
    if (status != HttpStatusCode.OK)
    {
      return context.Text("check.identity");
    }

    using var document = JsonDocument.Parse(text);
    if (document.RootElement.GetProperty("issuer").GetString() != issuer)
    {
      return context.Text("check.issuer", issuer);
    }

    (status, _) = await Request(installation, issuer, appKey, "/api/v2.0/media/record", cancellationToken);
    return status is null or >= HttpStatusCode.InternalServerError ? context.Text("check.media") : null;
  }

  private static async Task<(HttpStatusCode? Status, string Text)> Request(Installation installation, string issuer, string appKey, string path, CancellationToken cancellationToken)
  {
    var address = Address(installation);
    var scheme = installation.Env.Get("PROXY_TLS") == "false" ? "http" : "https";
    // The request never leaves the server, but the certificate belongs to the public domain and not to the local address.
    using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, AllowAutoRedirect = false };
    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
    using var request = new HttpRequestMessage(HttpMethod.Get, $"{scheme}://{address}{path}");
    request.Headers.TryAddWithoutValidation("App-Key", appKey);
    if (Uri.TryCreate(issuer, UriKind.Absolute, out var uri))
    {
      request.Headers.Host = uri.Authority;
      request.Headers.Add("X-Forwarded-Proto", uri.Scheme);
    }

    try
    {
      using var response = await client.SendAsync(request, cancellationToken);
      return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
    {
      return (null, string.Empty);
    }
  }

  /// <summary>
  /// Waits until the reverse proxy received its certificate, if it requests one itself.
  /// </summary>
  public async Task WaitForCertificate(OperationContext context, CancellationToken cancellationToken)
  {
    var env = context.Manageable.Env;
    if (env.Get("ACME_DOMAIN") is not { Length: > 0 } domain || env.Get("PROXY_TLS") == "false")
    {
      return;
    }

    var start = DateTime.UtcNow;
    while (!await HasCertificate(Address(context.Manageable), domain, cancellationToken))
    {
      var waited = DateTime.UtcNow - start;
      var reason = CertificateProblem(context.Manageable);
      // The first request may fail, while the network of the proxy starts.
      if (waited > CertificateTimeout || (reason is not null && waited > CertificateTimeout / 4))
      {
        throw new InstallerException("error.certificate", domain, reason ?? context.Text("check.certificate"));
      }

      await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }
  }

  private static async Task<bool> HasCertificate(string address, string domain, CancellationToken cancellationToken)
  {
    try
    {
      using var client = new TcpClient();
      var separator = address.LastIndexOf(':');
      using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      timeout.CancelAfter(TimeSpan.FromSeconds(5));
      await client.ConnectAsync(address[..separator], int.Parse(address[(separator + 1)..]), timeout.Token);
      await using var stream = new SslStream(client.GetStream());
      // Only the existence is checked here. The apps check whether they trust it.
      await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = domain, RemoteCertificateValidationCallback = (_, _, _, _) => true }, timeout.Token);
      return true;
    }
    catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
    {
      return false;
    }
  }

  private static string? CertificateProblem(Installation installation)
  {
    var file = Path.Combine(installation.PathOf("PROXY_LOGS", "./reverse-proxy/logs"), "error.log");
    try
    {
      return File.ReadLines(file).TakeLast(200).Select(line => FailedCertificate().Match(line)).LastOrDefault(match => match.Success)?.Groups[1].Value;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return null;
    }
  }

  private static string Address(Installation installation)
  {
    var port = installation.Env.Get("SSL_PORT") is { Length: > 0 } value ? value : "5050";
    return port.Contains(':') ? port : $"127.0.0.1:{port}";
  }

  private async Task LogFailure(string service, OperationContext context, CancellationToken cancellationToken)
  {
    var logs = await docker.Try(["logs", "--tail", "40", Services.Containers[service]], cancellationToken: cancellationToken);
    context.Log(Redactor.For(context.Installation).Clean(logs.Output + logs.Error));
  }

  [GeneratedRegex(@"\] \d+#\d+: (.+?),? while [a-z ]+, acme issuer")]
  private static partial Regex FailedCertificate();
}
