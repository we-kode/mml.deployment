using System.Text.Json;

namespace Mml.Installer.Terminal;

/// <summary>
/// The arguments of the command line.
/// </summary>
public sealed class Arguments
{
  /// <summary>
  /// The command. Empty opens the menu.
  /// </summary>
  public string Command { get; private set; } = string.Empty;

  /// <summary>
  /// The guide, backup or address.
  /// </summary>
  public string Name { get; private set; } = string.Empty;

  /// <summary>
  /// The answers.
  /// </summary>
  public Dictionary<string, string> Answers { get; } = [];

  /// <summary>
  /// The language.
  /// </summary>
  public string Language { get; private set; } = Environment.GetEnvironmentVariable("LANG")?.StartsWith("de") == true ? "de" : "en";

  /// <summary>
  /// Whether nothing is asked.
  /// </summary>
  public bool Yes { get; private set; }

  /// <summary>
  /// Whether only the plan is shown.
  /// </summary>
  public bool DryRun { get; private set; }

  /// <summary>
  /// Whether the web UI is only reachable from the server itself.
  /// </summary>
  public bool Local { get; private set; }

  /// <summary>
  /// The port of the web UI.
  /// </summary>
  public int Port { get; private set; } = 8080;

  /// <summary>
  /// Reads the arguments.
  /// </summary>
  public static Arguments Parse(string[] arguments, TextReader input)
  {
    var result = new Arguments();
    for (var index = 0; index < arguments.Length; index++)
    {
      var argument = arguments[index];
      string Next() => ++index < arguments.Length ? arguments[index] : throw new InstallerException("error.argument", argument);
      switch (argument)
      {
        case "--yes" or "-y":
          result.Yes = true;
          break;
        case "--dry-run":
          result.DryRun = true;
          break;
        case "--local":
          result.Local = true;
          break;
        case "--lang":
          result.Language = Next();
          break;
        case "--port":
          result.Port = int.TryParse(Next(), out var port) && port is > 0 and <= 65535 ? port : throw new InstallerException("error.argument", argument);
          break;
        case "--service":
          foreach (var service in Next().Split(','))
          {
            result.Services.Add(service);
          }

          break;
        case "--set":
          var pair = Next().Split('=', 2);
          result.Answers[pair[0]] = pair.Length == 2 ? pair[1] : throw new InstallerException("error.argument", argument);
          break;
        case "--answers":
          var file = Next();
          foreach (var (key, value) in ReadAnswers(file, input))
          {
            result.Answers[key] = value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetRawText() : value.ToString();
          }

          break;
        case var option when option.StartsWith('-'):
          throw new InstallerException("error.argument", option);
        case var command when result.Command.Length == 0:
          result.Command = command;
          break;
        default:
          result.Name = argument;
          break;
      }
    }

    if (result.Services.Count > 0)
    {
      foreach (var service in Discovery.Services.Containers.Keys)
      {
        result.Answers[$"service:{service}"] = result.Services.Contains(service) ? "true" : "false";
      }

      if (result.Services.FirstOrDefault(service => !Discovery.Services.Containers.ContainsKey(service)) is { } unknown)
      {
        throw new InstallerException("error.argument", unknown);
      }
    }

    return result;
  }

  private static Dictionary<string, JsonElement> ReadAnswers(string file, TextReader input)
  {
    try
    {
      return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(file == "-" ? input.ReadToEnd() : File.ReadAllText(file))!;
    }
    catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
    {
      throw new InstallerException("error.argument", $"--answers {file}");
    }
  }

  private HashSet<string> Services { get; } = [];
}
