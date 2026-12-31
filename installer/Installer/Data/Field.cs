namespace Mml.Installer.Data;

/// <summary>
/// A setting or a question to the admin.
/// </summary>
public sealed record Field
{
  /// <summary>
  /// The name of the answer.
  /// </summary>
  public required string Key { get; init; }

  /// <summary>
  /// The first version, which supports it. Empty for all.
  /// </summary>
  public string? From { get; init; }

  /// <summary>
  /// The section of the form.
  /// </summary>
  public string Group { get; init; } = "general";

  /// <summary>
  /// One of text, number, port, password, bool, choice, list, document, merge or info, which only shows its help.
  /// </summary>
  public string Type { get; init; } = "text";

  /// <summary>
  /// The heading the field is shown below.
  /// </summary>
  public LocalizedText? Section { get; init; }

  /// <summary>
  /// The label.
  /// </summary>
  public required LocalizedText Label { get; init; }

  /// <summary>
  /// A short explanation.
  /// </summary>
  public LocalizedText? Help { get; init; }

  /// <summary>
  /// The page of the documentation.
  /// </summary>
  public string? Docs { get; init; }

  /// <summary>
  /// The value, if nothing is set.
  /// </summary>
  public string Default { get; init; } = string.Empty;

  /// <summary>
  /// The options of a choice.
  /// </summary>
  public IReadOnlyList<FieldOption> Options { get; init; } = [];

  /// <summary>
  /// The stored value of an enabled switch.
  /// </summary>
  public string On { get; init; } = "true";

  /// <summary>
  /// The stored value of a disabled switch.
  /// </summary>
  public string Off { get; init; } = "false";

  /// <summary>
  /// Whether a value is required.
  /// </summary>
  public bool Required { get; init; }

  /// <summary>
  /// Whether the value can not be changed.
  /// </summary>
  public bool Locked { get; init; }

  /// <summary>
  /// The regular expression of valid values.
  /// </summary>
  public string? Pattern { get; init; }

  /// <summary>
  /// The field is only used, if all conditions match.
  /// </summary>
  public IReadOnlyList<Condition> When { get; init; } = [];

  /// <summary>
  /// The places the value is stored at, e.g. env:INSTANCE or identity:OpenId:Issuer.
  /// </summary>
  public IReadOnlyList<string> Targets { get; init; } = [];

  /// <summary>
  /// The services, which have to be started again after a change.
  /// </summary>
  public IReadOnlyList<string> Services { get; init; } = [];

  /// <summary>
  /// Whether most admins never need the field. It is shown in a closed section.
  /// </summary>
  public bool Advanced { get; init; }

  /// <summary>
  /// The format of a document, which is checked: json or yaml.
  /// </summary>
  public string? Format { get; init; }

  /// <summary>
  /// An example of the content.
  /// </summary>
  public string? Example { get; init; }

  /// <summary>
  /// Additional text, e.g. the difference of a file.
  /// </summary>
  public string? Detail { get; init; }
}
