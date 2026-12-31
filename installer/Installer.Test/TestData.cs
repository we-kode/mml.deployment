using System.Runtime.CompilerServices;
using Mml.Installer.Data;

namespace Mml.Installer.Test;

internal static class TestData
{
  public static readonly string Repository = Path.GetFullPath(Path.Combine(SourceFolder(), "..", ".."));

  public static readonly Catalog Catalog = new(Path.Combine(Repository, "installer", "data"), Repository);

  private static string SourceFolder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
