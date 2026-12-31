using System.Text.RegularExpressions;
using Mml.Installer.Data;
using Mml.Installer.Discovery;
using Mml.Installer.Operations;

namespace Mml.Installer.Test;

/// <summary>
/// Checks the data files, so a new version can not break the tool unnoticed.
/// </summary>
public partial class DataTests
{
  private static readonly string[] StepTypes = ["env.set", "env.remove", "env.rename", "json.set", "json.remove", "json.rename", "dir.create", "certs.trust", "sql", "restart", "check.queue", "check.url", "manual"];
  private static readonly string[] FieldTypes = ["text", "number", "port", "password", "bool", "choice", "document", "list", "info"];
  private static Catalog Catalog => TestData.Catalog;
  private static IEnumerable<Field> AllFields => [.. Catalog.Settings.Fields, .. Catalog.Install, .. Catalog.Passwords.Selection, .. Catalog.Versions.SelectMany(version => version.Questions), .. Catalog.Guides.SelectMany(guide => guide.Questions)];
  private static IEnumerable<Step> AllSteps => [.. Catalog.Versions.SelectMany(version => version.Steps), .. Catalog.Guides.SelectMany(guide => guide.Steps)];

  [Fact]
  public void EveryVariableOfTheDeploymentIsKnown()
  {
    var known = Catalog.Settings.Internal.Concat(Catalog.Settings.Fields.SelectMany(field => field.Targets).Where(target => target.StartsWith("env:")).Select(target => target[4..])).ToHashSet();
    var compose = Variable().Matches(Catalog.Template("docker-compose.yml")).Select(match => match.Groups[1].Value);
    var env = EnvVariable().Matches(Catalog.Template(".env")).Select(match => match.Groups[1].Value);
    Assert.Empty(compose.Concat(env).Distinct().Except(known));
  }

  [Fact]
  public void LatestVersionHasTheImagesOfAllServices()
  {
    Assert.All(Services.VersionVariables.Values, variable => Assert.True(Version.TryParse(Catalog.Latest.Images.GetValueOrDefault(variable), out _), variable));
    Assert.True(Catalog.Latest.PostgresMajor > 0);
    Assert.Contains($"pg{Catalog.Latest.PostgresMajor}", Catalog.Template(".env"));
  }

  [Fact]
  public void StepsAreValid()
  {
    Assert.All(AllSteps, step =>
    {
      Assert.Contains(step.Type, StepTypes);
      Assert.Contains(step.Phase, new[] { "", "database", "after" });
      Assert.True(step.Type.StartsWith("json.") || step.Type == "sql" ? Services.Applications.Contains(step.Service) : step.Service.Length == 0, step.Id);
      Assert.All(step.Services, service => Assert.Contains(service, Services.Containers.Keys));
    });
    Assert.All(Catalog.Versions, version => Assert.Equal(version.Steps.Count, version.Steps.Select(step => step.Id).Distinct().Count()));
  }

  [Fact]
  public void FieldsAreValid() => Assert.All(AllFields, field =>
  {
    Assert.Contains(field.Type, FieldTypes);
    Assert.Contains($"group.{field.Group}", Catalog.Texts["en"].Keys);
    Assert.All(field.Services, service => Assert.Contains(service, Services.Containers.Keys));
    if (field.Pattern is not null)
    {
      _ = new Regex(field.Pattern);
      Assert.True(field.Default.Length == 0 || Regex.IsMatch(field.Default, field.Pattern), field.Key);
    }
  });

  [Fact]
  public void FieldsFollowTheAnswersTheyDependOn()
  {
    var known = new HashSet<string>();
    foreach (var field in Catalog.Install)
    {
      Assert.All(field.When, condition => Assert.Contains(condition.Value["{answer:".Length..^1], known));
      known.Add(field.Key);
    }
  }

  [Fact]
  public void PlaceholdersAreKnown()
  {
    var texts = AllSteps.SelectMany(step => new[] { step.Value, step.Path }.Concat(step.Title.Values).Concat(step.When.Select(condition => condition.Value)))
      .Concat(AllFields.SelectMany(field => field.When.Select(condition => condition.Value))).Concat(Catalog.Files.Select(file => file.Target));
    var resolver = new Placeholders(null, new Dictionary<string, string>());
    Assert.All(texts, text => Assert.DoesNotContain("{", resolver.Resolve(text)));
  }

  [Fact]
  public void AllTextsExistInAllLanguages()
  {
    var english = Catalog.Texts["en"];
    Assert.All(Catalog.Texts.Values, texts =>
    {
      Assert.Equal(english.Keys.Order(), texts.Keys.Order());
      Assert.All(english, text => Assert.Equal(Number().Matches(text.Value).Select(match => match.Value).Order().Distinct(), Number().Matches(texts[text.Key]).Select(match => match.Value).Order().Distinct()));
    });
    var localized = AllFields.SelectMany(field => new[] { field.Label, field.Help, field.Section }.Concat(field.Options.SelectMany(option => new[] { option.Label, option.Help }))).Concat(AllSteps.Select(step => step.Title)).OfType<LocalizedText>();
    Assert.All(localized, text => Assert.Equal(Catalog.Texts.Keys.Order(), text.Keys.Order()));
  }

  [Fact]
  public void UsedTextsExist()
  {
    var source = Path.Combine(TestData.Repository, "installer", "Installer");
    var files = Directory.GetFiles(source, "*.*", SearchOption.AllDirectories).Where(file => file.EndsWith(".cs") || file.EndsWith(".js")).Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
    var used = files.SelectMany(file => UsedText().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value)).Distinct();
    Assert.Empty(used.Except(Catalog.Texts["en"].Keys));
  }

  [Fact]
  public void DeploymentFilesExist() => Assert.All(Catalog.Files, file => Assert.NotEmpty(Catalog.Template(file.Source)));

  [GeneratedRegex(@"\$\{([A-Z_]+)")]
  private static partial Regex Variable();

  [GeneratedRegex(@"^#? ?([A-Z_]+)=", RegexOptions.Multiline)]
  private static partial Regex EnvVariable();

  [GeneratedRegex(@"\{\d\}")]
  private static partial Regex Number();

  [GeneratedRegex(@"(?:Text|InstallerException|\bt)\(\s*[""']([a-z]+\.[A-Za-z]+)[""']")]
  private static partial Regex UsedText();
}
