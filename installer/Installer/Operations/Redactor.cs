using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Removes the secrets of an installation from texts.
/// </summary>
public sealed partial class Redactor
{
  private readonly List<string> secrets;

  /// <summary>
  /// Creates a redactor for known secrets.
  /// </summary>
  public Redactor(IEnumerable<string?> secrets) => this.secrets = [.. secrets.OfType<string>().Select(secret => secret.Trim()).Where(secret => secret.Length >= 5).Distinct().OrderByDescending(secret => secret.Length)];

  /// <summary>
  /// Creates a redactor for the secrets of an installation.
  /// </summary>
  public static Redactor For(Installation? installation)
  {
    if (installation is not { Manageable: true })
    {
      return new Redactor([]);
    }

    List<string?> found = [.. installation.Env.Keys.Where(key => key.EndsWith("_SECRET")).Select(installation.Env.Get)];
    foreach (var service in Services.Applications)
    {
      Try(() => Collect(installation.ReadAppSettings(service).Root, string.Empty, found));
    }

    Try(() => found.Add(File.ReadAllText(Path.Combine(installation.PathOf("SECRETS_VOL"), installation.Env.Get("POSTGRES_PASSWORD_FILE") ?? string.Empty))));
    return new Redactor(found);
  }

  /// <summary>
  /// Replaces all secrets.
  /// </summary>
  public string Clean(string text)
  {
    foreach (var secret in secrets)
    {
      text = text.Replace(secret, "***");
    }

    return Assignment().Replace(text, "$1***");
  }

  private static void Collect(JsonNode? node, string name, List<string?> found)
  {
    switch (node)
    {
      case JsonObject values:
        foreach (var (key, value) in values)
        {
          Collect(value, key, found);
        }

        break;
      case JsonArray items:
        foreach (var item in items)
        {
          Collect(item, name, found);
        }

        break;
      case JsonValue value when SecretName().IsMatch(name):
        found.Add(value.ToString());
        break;
      case JsonValue value:
        found.AddRange(Password().Matches(value.ToString()).Select(match => match.Groups[1].Value));
        break;
    }
  }

  private static void Try(Action action)
  {
    try
    {
      action();
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InstallerException or System.Text.Json.JsonException)
    {
      // Without the file there is no secret to remove.
    }
  }

  [GeneratedRegex("(password|secret|_KEY$|^APP_KEY$)", RegexOptions.IgnoreCase)]
  private static partial Regex SecretName();

  [GeneratedRegex(@"password\s*=\s*([^;,]+)", RegexOptions.IgnoreCase)]
  private static partial Regex Password();

  [GeneratedRegex(@"((?:password|secret|access_token|refresh_token)[""']?\s*[=:]\s*[""']?)[^\s;,""'&]+", RegexOptions.IgnoreCase)]
  private static partial Regex Assignment();
}
