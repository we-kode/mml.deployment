using System.Text.Json;
using Mml.Installer.Commands;
using Mml.Installer.Configuration;

namespace Mml.Installer.Discovery;

/// <summary>
/// Finds the installation of the server.
/// </summary>
public sealed class InstallationFinder(ICommandRunner commands, InstallerOptions options)
{
  private const string Label = "com.docker.compose.project";
  private static readonly string[] VersionVariables = ["PG_VERSION", "REDIS_VERSION", "RABBITMQ_VERSION", "NGINX_VERSION"];
  private static readonly string[] DefaultFiles = ["docker-compose.yml", "docker-compose.override.yml", "docker-compose.yaml", "docker-compose.override.yaml", "compose.yml", "compose.override.yml", "compose.yaml", "compose.override.yaml"];

  /// <summary>
  /// Returns the installation or null, if there is none.
  /// </summary>
  public async Task<Installation?> Find(CancellationToken cancellationToken = default)
  {
    var containers = await Containers(cancellationToken);
    if (containers.Count == 0)
    {
      return FindFolder();
    }

    var services = containers.Select(container => State(container)).OrderBy(state => Services.Containers.Keys.ToList().IndexOf(state.Name)).ToList();
    var folders = containers.Select(container => LabelOf(container, $"{Label}.working_dir")).Distinct().ToList();
    var first = containers[0];
    var folder = folders.Count == 1 && folders[0] is { } single ? single : options.Folder;
    var envPath = LabelOf(first, $"{Label}.environment_file") is { Length: > 0 } file ? file.Split(',')[0] : Path.Combine(folder, ".env");
    var manageable = folders.Count == 1 && folders[0] is not null && File.Exists(envPath);
    var files = LabelOf(first, $"{Label}.config_files")?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
    return new Installation
    {
      Folder = folder,
      Project = LabelOf(first, Label),
      ComposeFiles = files.All(name => Path.GetDirectoryName(name) == folder && DefaultFiles.Contains(Path.GetFileName(name))) ? [] : files,
      EnvPath = envPath,
      Env = EnvFile.Parse(manageable ? File.ReadAllText(envPath) : string.Empty),
      Manageable = manageable,
      Services = services
    };
  }

  private Installation? FindFolder()
  {
    var compose = Path.Combine(options.Folder, "docker-compose.yml");
    var env = Path.Combine(options.Folder, ".env");
    return File.Exists(compose) && File.Exists(env) && File.ReadAllText(compose).Contains("wekode.mml.identity")
      ? new Installation { Folder = options.Folder, EnvPath = env, Env = EnvFile.Parse(File.ReadAllText(env)), Manageable = true }
      : null;
  }

  private async Task<List<JsonElement>> Containers(CancellationToken cancellationToken)
  {
    var list = await commands.Run("docker", ["ps", "-a", "--filter", "name=wekode.mml", "--format", "{{.Names}}"], cancellationToken: cancellationToken);
    if (list.ExitCode != 0)
    {
      throw new InstallerException("error.docker", list.Error.Trim());
    }

    var names = list.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Intersect(Services.Containers.Values).ToList();
    if (names.Count == 0)
    {
      return [];
    }

    var details = await commands.Run("docker", ["inspect", "--type", "container", .. names], cancellationToken: cancellationToken);
    using var document = JsonDocument.Parse(details.Output);
    return [.. document.RootElement.EnumerateArray().Select(element => element.Clone())];
  }

  private static ServiceState State(JsonElement container)
  {
    var name = container.GetProperty("Name").GetString()!.TrimStart('/');
    var state = container.GetProperty("State");
    return new ServiceState(
      Services.Containers.First(service => service.Value == name).Key,
      container.GetProperty("Config").GetProperty("Image").GetString()!,
      state.GetProperty("Status").GetString()!,
      state.TryGetProperty("Health", out var health) && health.ValueKind == JsonValueKind.Object ? health.GetProperty("Status").GetString() : null,
      container.GetProperty("RestartCount").GetInt32(),
      VersionOf(container.GetProperty("Config")));
  }

  private static string? VersionOf(JsonElement config)
  {
    var variables = config.TryGetProperty("Env", out var env) && env.ValueKind == JsonValueKind.Array ? env.EnumerateArray().Select(variable => variable.GetString()!.Split('=', 2)).ToList() : [];
    // The packages of PostgreSQL have a suffix, e.g. 18.7-1.pgdg13+5.
    var version = variables.FirstOrDefault(variable => VersionVariables.Contains(variable[0]))?[1].Split('-')[0];
    return version ?? config.GetProperty("Image").GetString()!.Split('@')[0].Split(':').ElementAtOrDefault(1);
  }

  private static string? LabelOf(JsonElement container, string name) =>
    container.GetProperty("Config").TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(name, out var value) ? value.GetString() : null;
}
