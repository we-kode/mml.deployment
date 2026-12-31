using System.Security.Cryptography;
using System.Text;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Updates the deployment files and recognizes changes of the admin.
/// </summary>
public sealed class DeploymentFiles(Catalog catalog, HostFiles files)
{
  /// <summary>
  /// Returns a question for every file, which was changed by the admin and has a new version.
  /// </summary>
  public async Task<IReadOnlyList<Field>> Conflicts(Installation installation, CancellationToken cancellationToken)
  {
    List<Field> fields = [];
    foreach (var file in catalog.Files)
    {
      var target = Target(installation, file);
      if (!File.Exists(target))
      {
        continue;
      }

      var current = Hash(await File.ReadAllTextAsync(target, cancellationToken));
      var next = catalog.Template(file.Source);
      if (current == Hash(next) || catalog.KnownFiles.GetValueOrDefault(file.Source)?.Contains(current) == true)
      {
        continue;
      }

      fields.Add(new Field
      {
        Key = Key(file),
        Group = "files",
        Type = "choice",
        Default = string.Empty,
        Required = true,
        Label = new LocalizedText { ["en"] = file.Source },
        Help = catalog.Localized("files.changed"),
        Options = [new FieldOption("replace", catalog.Localized("files.replace")), new FieldOption("keep", catalog.Localized("files.keep")), new FieldOption("edit", catalog.Localized("files.edit"))],
        Detail = await files.Difference(target, next, cancellationToken)
      });
      fields.Add(new Field
      {
        Key = ContentKey(file),
        Group = "files",
        Type = "merge",
        Required = true,
        Default = next.TrimEnd(),
        Label = new LocalizedText { ["en"] = file.Source },
        Help = catalog.Localized("files.editHelp"),
        Detail = fields[^1].Detail,
        When = [new Condition { Value = $"{{answer:{Key(file)}}}", Is = "edit" }]
      });
    }

    return fields;
  }

  /// <summary>
  /// Copies all files, which the admin does not want to keep.
  /// </summary>
  public async Task Copy(Installation installation, IReadOnlyDictionary<string, string> answers, CancellationToken cancellationToken)
  {
    foreach (var file in catalog.Files.Where(file => answers.GetValueOrDefault(Key(file)) != "keep"))
    {
      await files.Write(Target(installation, file), answers.GetValueOrDefault(Key(file)) == "edit" ? answers[ContentKey(file)].ReplaceLineEndings("\n") + "\n" : catalog.Template(file.Source), StepExecutor.Owner(installation), file.Mode, cancellationToken);
    }
  }

  private static string ContentKey(ManagedFile file) => $"content:{file.Source}";

  private static string Key(ManagedFile file) => $"file:{file.Source}";

  private static string Target(Installation installation, ManagedFile file) => Path.GetFullPath(new Placeholders(installation, new Dictionary<string, string>()).Resolve(file.Target));

  private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));
}
