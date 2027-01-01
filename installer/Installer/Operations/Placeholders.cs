using System.Text.RegularExpressions;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Replaces placeholders of the data files, e.g. {env:INSTANCE}.
/// </summary>
public sealed partial class Placeholders(Installation? installation, IReadOnlyDictionary<string, string> answers)
{
  /// <summary>
  /// Replaces all placeholders.
  /// </summary>
  public string Resolve(string text) => Placeholder().Replace(text, match => Value(match.Groups[1].Value, match.Groups[2].Value));

  /// <summary>
  /// Checks all conditions.
  /// </summary>
  public bool Matches(IEnumerable<Condition> conditions) => conditions.All(condition => condition.Matches(Resolve(condition.Value)));

  private string Value(string name, string argument)
  {
    if (name == "answer")
    {
      return answers.GetValueOrDefault(argument, string.Empty);
    }

    if (installation is null)
    {
      return string.Empty;
    }

    switch (name)
    {
      case "dir":
        return installation.Folder;
      case "env":
        return installation.Env.Get(argument) ?? string.Empty;
      case "path":
        var parts = argument.Split('|');
        return installation.PathOf(parts[0], parts.ElementAtOrDefault(1) ?? string.Empty);
      case "json":
        var separator = argument.IndexOf(':');
        return installation.ReadAppSettings(argument[..separator]).Get(argument[(separator + 1)..]) ?? string.Empty;
      case "pgMajor":
        return installation.PostgresMajor?.ToString() ?? string.Empty;
      case "pgVector":
        return installation.Env.Get("POSTGRES_IMAGE") is null or "" || installation.Env.Get("POSTGRES_IMAGE")!.Contains("pgvector") ? "true" : "false";
      default:
        throw new InvalidOperationException(name);
    }
  }

  [GeneratedRegex(@"\{(answer|env|path|json|dir|pgMajor|pgVector)(?::([^}]+))?\}")]
  private static partial Regex Placeholder();
}
