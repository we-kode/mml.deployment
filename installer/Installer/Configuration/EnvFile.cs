using System.Text.RegularExpressions;

namespace Mml.Installer.Configuration;

/// <summary>
/// Edits an env file and keeps its comments and order.
/// </summary>
public sealed partial class EnvFile
{
  private readonly List<string> lines;
  private readonly string newLine;

  private EnvFile(string text)
  {
    newLine = text.Contains("\r\n") ? "\r\n" : "\n";
    lines = [.. text.ReplaceLineEndings("\n").Split('\n')];
  }

  /// <summary>
  /// The names of all set variables.
  /// </summary>
  public IEnumerable<string> Keys => lines.Select(line => Assignment().Match(line)).Where(match => match.Success).Select(match => match.Groups[1].Value).Distinct();

  /// <summary>
  /// Reads the content of an env file.
  /// </summary>
  public static EnvFile Parse(string text) => new(text);

  /// <summary>
  /// Returns the value of a variable or null, if it is not set.
  /// </summary>
  public string? Get(string key)
  {
    var index = Find(key);
    return index < 0 ? null : Unquote(Assignment().Match(lines[index]).Groups[2].Value.Trim());
  }

  /// <summary>
  /// Sets a variable. A commented out variable is set at its place.
  /// </summary>
  public void Set(string key, string value)
  {
    if (value.Contains('\n') || value.Contains('\r'))
    {
      throw new ArgumentException("Line breaks are not allowed.", nameof(value));
    }

    var line = $"{key}={Quote(value)}";
    var index = Find(key);
    if (index < 0)
    {
      index = lines.FindIndex(l => Regex.IsMatch(l, $@"^\s*#+\s*{Regex.Escape(key)}\s*="));
    }

    if (index >= 0)
    {
      lines[index] = line;
      return;
    }

    var end = lines.Count;
    while (end > 0 && lines[end - 1].Length == 0)
    {
      end--;
    }

    lines.Insert(end, line);
    if (end == lines.Count - 1)
    {
      lines.Add(string.Empty);
    }
  }

  /// <summary>
  /// Removes a variable.
  /// </summary>
  public void Remove(string key) => lines.RemoveAll(line => Assignment().Match(line) is { Success: true } match && match.Groups[1].Value == key);

  /// <inheritdoc/>
  public override string ToString() => string.Join(newLine, lines);

  private int Find(string key) => lines.FindLastIndex(line => Assignment().Match(line) is { Success: true } match && match.Groups[1].Value == key);

  private static string Unquote(string value)
  {
    if (value.StartsWith('\'') && value.IndexOf('\'', 1) is var single and > 0)
    {
      return value[1..single];
    }

    if (value.StartsWith('"') && DoubleQuoted().Match(value) is { Success: true } match)
    {
      return Regex.Replace(match.Groups[1].Value, @"\\([\\""$])", "$1");
    }

    return Comment().Replace(value, string.Empty).TrimEnd();
  }

  private static string Quote(string value)
  {
    if (Plain().IsMatch(value))
    {
      return value;
    }

    return value.Contains('\'') ? $"\"{Regex.Replace(value, @"[\\""$]", @"\$0")}\"" : $"'{value}'";
  }

  [GeneratedRegex(@"^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$")]
  private static partial Regex Assignment();

  [GeneratedRegex("""^"((?:[^"\\]|\\.)*)" """, RegexOptions.IgnorePatternWhitespace)]
  private static partial Regex DoubleQuoted();

  [GeneratedRegex(@"(^|\s+)#.*$")]
  private static partial Regex Comment();

  [GeneratedRegex(@"^[A-Za-z0-9_./:,@%+=\-]*$")]
  private static partial Regex Plain();
}
