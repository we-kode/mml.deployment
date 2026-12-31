using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;

namespace Mml.Installer.Discovery;

/// <summary>
/// Looks for newer images of the infrastructure services at Docker Hub.
/// </summary>
public sealed partial class ImageVersions(HttpClient client, DockerClient docker)
{
  private const string Postgres = "pgvector/pgvector";
  private static readonly Dictionary<string, string> Repositories = new() { ["cache"] = "redis", ["mbus"] = "rabbitmq", ["proxy"] = "nginx" };
  private readonly ConcurrentDictionary<string, (DateTime Until, Task<JsonElement?> Result)> cache = new();

  /// <summary>
  /// The infrastructure services.
  /// </summary>
  public static IEnumerable<string> Infrastructure => Repositories.Keys.Prepend("db");

  /// <summary>
  /// Returns the newer versions of all infrastructure services.
  /// </summary>
  public async Task<IReadOnlyList<ServiceUpdate>> Find(Installation installation, CancellationToken cancellationToken) =>
    await Task.WhenAll(installation.Services.Where(state => Infrastructure.Contains(state.Name)).Select(state => state.Name == "db" ? Database(installation, state, cancellationToken) : Service(state, cancellationToken)));

  private async Task<ServiceUpdate> Service(ServiceState state, CancellationToken cancellationToken)
  {
    var repository = Repositories[state.Name];
    if (state.Image.Split(':')[0] != repository || !Version.TryParse(state.Version, out var current))
    {
      return new ServiceUpdate(state.Name, [], false, false);
    }

    var tags = await Request($"library/{repository}/tags?page_size=100&ordering=last_updated", cancellationToken);
    // Even minor versions of nginx are stable, odd ones are the main line.
    var versions = Names(tags).Where(name => Exact().IsMatch(name)).Select(Version.Parse)
      .Where(version => version > current && (state.Name != "proxy" || version.Minor % 2 == current.Minor % 2 || version.Major != current.Major))
      .GroupBy(version => version.Major).OrderBy(group => group.Key).Select(group => group.Max()!.ToString()).ToList();
    return new ServiceUpdate(state.Name, versions, false, tags is not null);
  }

  private async Task<ServiceUpdate> Database(Installation installation, ServiceState state, CancellationToken cancellationToken)
  {
    var parts = state.Image.Split('@')[0].Split(':');
    var repository = parts[0].Contains('/') ? parts[0] : $"library/{parts[0]}";
    if (repository is not (Postgres or "library/postgres") || parts.Length != 2)
    {
      return new ServiceUpdate(state.Name, [], false, false);
    }

    var tags = Request($"{Postgres}/tags?page_size=100&ordering=last_updated", cancellationToken);
    var tag = Request($"{repository}/tags/{parts[1]}", cancellationToken);
    var local = docker.Try(["image", "inspect", "--format", "{{json .RepoDigests}}", state.Image], cancellationToken: cancellationToken);
    await Task.WhenAll(tags, tag, local);
    var digest = (await tag) is { } found && found.TryGetProperty("digest", out var value) ? value.GetString() : null;
    var majors = Names(await tags).Select(name => Major().Match(name)).Where(match => match.Success).Select(match => int.Parse(match.Groups[1].Value)).Where(major => major > installation.PostgresMajor).Order().Select(major => major.ToString()).ToList();
    var known = (await local).Output;
    return new ServiceUpdate(state.Name, majors, digest is not null && known.Contains("sha256:") && !known.Contains(digest), await tags is not null);
  }

  private async Task<JsonElement?> Request(string path, CancellationToken cancellationToken)
  {
    if (cache.TryGetValue(path, out var entry) && entry.Until > DateTime.UtcNow)
    {
      return await entry.Result.WaitAsync(cancellationToken);
    }

    // The request belongs to all callers, so it does not end with the first one.
    var request = Load(path);
    cache[path] = (DateTime.UtcNow.AddMinutes(1), request);
    var result = await request.WaitAsync(cancellationToken);
    cache[path] = (DateTime.UtcNow.AddMinutes(result is null ? 5 : 60), request);
    return result;
  }

  private async Task<JsonElement?> Load(string path)
  {
    try
    {
      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
      return await client.GetFromJsonAsync<JsonElement>($"https://hub.docker.com/v2/repositories/{path}", timeout.Token);
    }
    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
    {
      // Without internet only the versions known to the tool are offered.
      return null;
    }
  }

  private static IEnumerable<string> Names(JsonElement? tags) => tags is { } list && list.TryGetProperty("results", out var results) ? results.EnumerateArray().Select(tag => tag.GetProperty("name").GetString()!) : [];

  [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
  private static partial Regex Exact();

  [GeneratedRegex(@"^pg(\d+)$")]
  private static partial Regex Major();
}
