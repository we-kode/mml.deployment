using System.Text.RegularExpressions;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Completes and validates answers.
/// </summary>
public static class Fields
{
  /// <summary>
  /// Returns the answers of all fields. Values and defaults are used for missing ones.
  /// </summary>
  public static Dictionary<string, string> Complete(IEnumerable<Field> fields, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> answers) =>
    fields.ToDictionary(field => field.Key, field => (!field.Locked && answers.TryGetValue(field.Key, out var answer) ? Trim(field, answer) : null) ?? values.GetValueOrDefault(field.Key, field.Default));

  /// <summary>
  /// Returns the errors of all used fields.
  /// </summary>
  public static Dictionary<string, string> Validate(IEnumerable<Field> fields, IReadOnlyDictionary<string, string> answers, Installation? installation, OperationContext context)
  {
    var placeholders = new Placeholders(installation, answers);
    return fields.Where(field => !field.Locked && placeholders.Matches(field.When))
      .Select(field => (field.Key, Error: Error(field, answers[field.Key])))
      .Where(result => result.Error is not null)
      .ToDictionary(result => result.Key, result => context.Text(result.Error!));
  }

  private static string? Error(Field field, string value)
  {
    if (field is { Type: "bool", Required: true } && value != field.On)
    {
      return "field.accept";
    }

    if (value.Length == 0)
    {
      return field.Required ? "field.required" : null;
    }

    var valid = field.Type switch
    {
      "number" => long.TryParse(value, out var number) && number is > 0 and <= int.MaxValue,
      "port" => int.TryParse(value, out var port) && port is > 0 and <= 65535,
      "bool" => value == field.On || value == field.Off,
      "document" or "merge" => value.Length <= 200_000,
      "choice" => field.Options.Any(option => option.Value == value),
      _ => !value.Any(char.IsControl) && (field.Pattern is null || Regex.IsMatch(value, field.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
    };
    return valid ? null : "field.invalid";
  }

  private static string Trim(Field field, string value) => field.Type == "password" ? value : value.Trim();
}
