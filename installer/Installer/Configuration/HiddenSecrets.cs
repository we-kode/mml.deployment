using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mml.Installer.Configuration;

/// <summary>
/// Hides the secrets of a configuration file, while the admin edits it.
/// </summary>
public static partial class HiddenSecrets
{
  /// <summary>
  /// The text shown instead of a secret.
  /// </summary>
  public const string Hidden = "********";

  /// <summary>
  /// Returns the content without its secrets.
  /// </summary>
  public static string Hide(string content, string? format)
  {
    if (format != "json")
    {
      return Line().Replace(content.ReplaceLineEndings("\n"), $"$1{Hidden}").Trim();
    }

    var settings = JsonSettings.Parse(content);
    Change(settings.Root, string.Empty, (_, name, value) => IsSecret(name) && value.Length > 0 ? Hidden : Password().Replace(value, $"$1{Hidden}"));
    return settings.ToString().Trim();
  }

  /// <summary>
  /// Returns the content with the secrets of the current one at the places, which are still hidden.
  /// </summary>
  public static string Restore(string content, string current, string? format)
  {
    if (format != "json")
    {
      var secrets = Line().Matches(current).GroupBy(match => match.Groups[2].Value).ToDictionary(group => group.Key, group => group.Last().Groups[3].Value);
      return Line().Replace(content.ReplaceLineEndings("\n"), match => match.Groups[3].Value == Hidden ? match.Groups[1].Value + secrets.GetValueOrDefault(match.Groups[2].Value, Hidden) : match.Value).TrimEnd() + "\n";
    }

    var settings = JsonSettings.Parse(content);
    var known = JsonSettings.Parse(current);
    Change(settings.Root, string.Empty, (path, _, value) => !value.Contains(Hidden) || known.Get(path) is not { } secret ? value
      : value == Hidden ? secret
      : Password().Match(secret) is { Success: true } match ? value.Replace(Hidden, match.Groups[2].Value) : value);
    return settings.ToString();
  }

  /// <summary>
  /// Whether the content still contains a hidden secret, e.g. because a new one was not entered.
  /// </summary>
  public static bool IsIncomplete(string content) => content.Contains(Hidden);

  private static void Change(JsonNode? node, string path, Func<string, string, string, string> change)
  {
    switch (node)
    {
      case JsonObject values:
        foreach (var name in values.Select(value => value.Key).ToList())
        {
          values[name] = Changed(values[name], Join(path, name), name, change);
        }

        break;
      case JsonArray items:
        for (var index = 0; index < items.Count; index++)
        {
          items[index] = Changed(items[index], Join(path, index.ToString()), string.Empty, change);
        }

        break;
    }
  }

  private static JsonNode? Changed(JsonNode? node, string path, string name, Func<string, string, string, string> change)
  {
    if (node?.GetValueKind() == JsonValueKind.String)
    {
      return JsonValue.Create(change(path, name, node.GetValue<string>()));
    }

    Change(node, path, change);
    // A node can only have one parent, so it is added again as a copy.
    return node?.DeepClone();
  }

  private static string Join(string path, string name) => path.Length == 0 ? name : $"{path}:{name}";

  private static bool IsSecret(string name) => SecretName().IsMatch(name);

  [GeneratedRegex(@"^([ \t]*(requirepass|masterauth|default_pass)[ \t]*=?[ \t]*)(\S+)", RegexOptions.Multiline)]
  private static partial Regex Line();

  [GeneratedRegex(@"(password$|secret$|_KEY$|^APP_KEY$)", RegexOptions.IgnoreCase)]
  private static partial Regex SecretName();

  [GeneratedRegex(@"((?:^|[;,])\s*(?:password|pwd)\s*=\s*)([^;,]+)", RegexOptions.IgnoreCase)]
  private static partial Regex Password();
}
