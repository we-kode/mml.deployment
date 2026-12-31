using System.Text.Json;

namespace Mml.Installer.Data;

/// <summary>
/// The data files and deployment files, which are part of the image.
/// </summary>
public sealed class Catalog
{
  /// <summary>
  /// The options all data is read and sent with.
  /// </summary>
  public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };
  private readonly string templates;

  /// <summary>
  /// Reads all data files.
  /// </summary>
  /// <param name="data">The folder of the data files.</param>
  /// <param name="templates">The folder with the files of the deployment repository.</param>
  public Catalog(string data, string templates)
  {
    this.templates = templates;
    Versions = [.. ReadAll<VersionData>(Path.Combine(data, "versions")).OrderBy(version => System.Version.Parse(version.Version))];
    Guides = ReadAll<Guide>(Path.Combine(data, "guides"));
    Settings = Read<SettingsData>(Path.Combine(data, "settings.json"));
    Passwords = Read<PasswordData>(Path.Combine(data, "passwords.json"));
    var install = Read<IReadOnlyList<Field>>(Path.Combine(data, "install.json")).ToLookup(field => field.Group == "passwords");
    // The names depend on the mode, which is the first question about passwords.
    Install = [.. install[false], .. Passwords.Fields.Take(1), .. install[true], .. Passwords.Fields.Skip(1)];
    Files = Read<IReadOnlyList<ManagedFile>>(Path.Combine(data, "files.json"));
    KnownFiles = Read<Dictionary<string, HashSet<string>>>(Path.Combine(data, "known-files.json"));
    Texts = Directory.GetFiles(Path.Combine(data, "texts"), "*.json").ToDictionary(file => Path.GetFileNameWithoutExtension(file), Read<Dictionary<string, string>>);
  }

  /// <summary>
  /// All versions, the latest at the end.
  /// </summary>
  public IReadOnlyList<VersionData> Versions { get; }

  /// <summary>
  /// The version the deployment files of the image belong to.
  /// </summary>
  public VersionData Latest => Versions[^1];

  /// <summary>
  /// The guided changes.
  /// </summary>
  public IReadOnlyList<Guide> Guides { get; }

  /// <summary>
  /// The settings.
  /// </summary>
  public SettingsData Settings { get; }

  /// <summary>
  /// The questions of a new installation.
  /// </summary>
  public IReadOnlyList<Field> Install { get; }

  /// <summary>
  /// The questions about passwords.
  /// </summary>
  public PasswordData Passwords { get; }

  /// <summary>
  /// The deployment files.
  /// </summary>
  public IReadOnlyList<ManagedFile> Files { get; }

  /// <summary>
  /// The hashes of the deployment files of all released versions.
  /// </summary>
  public IReadOnlyDictionary<string, HashSet<string>> KnownFiles { get; }

  /// <summary>
  /// The texts by language and key.
  /// </summary>
  public IReadOnlyDictionary<string, Dictionary<string, string>> Texts { get; }

  /// <summary>
  /// Returns a text of a language with its values.
  /// </summary>
  public string Text(string language, string key, params object[] arguments)
  {
    var text = Texts.GetValueOrDefault(language)?.GetValueOrDefault(key) ?? Texts["en"].GetValueOrDefault(key) ?? key;
    return arguments.Length == 0 ? text : string.Format(text, arguments);
  }

  /// <summary>
  /// Returns a text with its values in all languages.
  /// </summary>
  public LocalizedText Localized(string key, params object[] arguments)
  {
    var text = new LocalizedText();
    foreach (var language in Texts.Keys)
    {
      text[language] = Text(language, key, arguments);
    }

    return text;
  }

  /// <summary>
  /// Reads a deployment file with Linux line endings.
  /// </summary>
  public string Template(string source) => File.ReadAllText(Path.Combine(templates, source)).ReplaceLineEndings("\n");

  private static T Read<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) ?? throw new InvalidDataException(file);

  private static IReadOnlyList<T> ReadAll<T>(string folder) => [.. Directory.GetFiles(folder, "*.json").Order().Select(Read<T>)];
}
