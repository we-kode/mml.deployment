using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mml.Installer.Configuration;

/// <summary>
/// Edits an appsettings file. Paths are separated by colons and not case sensitive, like in .NET.
/// </summary>
public sealed class JsonSettings
{
  private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
  private readonly JsonObject root;

  private JsonSettings(JsonObject root) => this.root = root;

  /// <summary>
  /// The settings.
  /// </summary>
  public JsonNode Root => root;

  /// <summary>
  /// Reads the content of an appsettings file.
  /// </summary>
  public static JsonSettings Parse(string text) =>
    new(JsonNode.Parse(text.TrimStart('\uFEFF'), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject());

  /// <summary>
  /// Returns a value as text or null, if it is not set.
  /// </summary>
  public string? Get(string path) => Find(path) switch
  {
    null => null,
    JsonValue value => value.ToString(),
    JsonArray items when items.All(item => item is JsonValue) => string.Join(", ", items.Select(item => item!.ToString())),
    var node => node.ToJsonString()
  };

  /// <summary>
  /// Sets a value and keeps the type of an existing one.
  /// </summary>
  public void Set(string path, string value) => Set(path, current => Convert(current, value));

  /// <summary>
  /// Sets a list of texts.
  /// </summary>
  public void SetList(string path, IEnumerable<string> values) => Set(path, _ => new JsonArray([.. values.Select(value => (JsonNode)JsonValue.Create(value)!)]));

  private void Set(string path, Func<JsonNode?, JsonNode> create)
  {
    var keys = path.Split(':');
    JsonNode parent = root;
    foreach (var key in keys[..^1])
    {
      var next = Child(parent, key);
      if (next is null)
      {
        next = new JsonObject();
        SetChild(parent, key, next);
      }

      parent = next;
    }

    SetChild(parent, keys[^1], create(Child(parent, keys[^1])));
  }

  /// <summary>
  /// Removes a value or section.
  /// </summary>
  public void Remove(string path)
  {
    if (Parent(path) is JsonObject parent && Name(parent, path.Split(':')[^1]) is { } name)
    {
      parent.Remove(name);
    }
  }

  /// <summary>
  /// Renames a value or section, if it exists and the new name is free.
  /// </summary>
  public void Rename(string path, string newName)
  {
    if (Parent(path) is not JsonObject parent || Name(parent, path.Split(':')[^1]) is not { } name || Name(parent, newName) is not null)
    {
      return;
    }

    var entries = parent.ToList();
    parent.Clear();
    foreach (var (key, node) in entries)
    {
      parent.Add(key == name ? newName : key, node);
    }
  }

  /// <inheritdoc/>
  public override string ToString() => root.ToJsonString(Options).ReplaceLineEndings("\n") + "\n";

  private JsonNode? Find(string path) => path.Split(':').Aggregate<string, JsonNode?>(root, (node, key) => node is null ? null : Child(node, key));

  private JsonNode? Parent(string path) => path.Contains(':') ? Find(path[..path.LastIndexOf(':')]) : root;

  private static JsonNode? Child(JsonNode node, string key) => node switch
  {
    JsonObject values => Name(values, key) is { } name ? values[name] : null,
    JsonArray items => int.TryParse(key, out var index) && index >= 0 && index < items.Count ? items[index] : null,
    _ => null
  };

  private static void SetChild(JsonNode node, string key, JsonNode? value)
  {
    if (node is JsonArray items)
    {
      items[int.Parse(key)] = value;
      return;
    }

    var values = node.AsObject();
    values[Name(values, key) ?? key] = value;
  }

  private static string? Name(JsonObject values, string key) => values.Select(value => value.Key).FirstOrDefault(name => name.Equals(key, StringComparison.OrdinalIgnoreCase));

  private static JsonNode Convert(JsonNode? current, string value) => current?.GetValueKind() switch
  {
    JsonValueKind.Number when long.TryParse(value, out var number) => JsonValue.Create(number),
    JsonValueKind.True or JsonValueKind.False when bool.TryParse(value, out var flag) => JsonValue.Create(flag),
    _ => JsonValue.Create(value)!
  };
}
