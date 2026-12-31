using System.Net;
using Mml.Installer.Configuration;

namespace Mml.Installer.Operations;

/// <summary>
/// Reads and writes the public pages with the privacy policy and the legal information.
/// </summary>
public sealed class InformationPages(HostFiles files)
{
  private const string Marker = "<meta name=\"generator\" content=\"My Media Lib\">";
  private const string Start = "<main>\n<p>";
  private const string End = "</p>\n</main>";

  /// <summary>
  /// The names of the pages, which are also the keys of their questions.
  /// </summary>
  public static readonly IReadOnlyList<string> Names = ["privacy", "legal"];

  /// <summary>
  /// Returns the text or html of a page. A missing page is empty.
  /// </summary>
  public static string Read(string folder, string name)
  {
    var path = Path.Combine(folder, $"{name}.html");
    var content = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    var (start, end) = (content.IndexOf(Start, StringComparison.Ordinal), content.LastIndexOf(End, StringComparison.Ordinal));
    return content.Contains(Marker) && start >= 0 && end > start ? WebUtility.HtmlDecode(content[(start + Start.Length)..end].Replace("</p>\n<p>", "\n\n").Replace("<br>\n", "\n")) : content;
  }

  /// <summary>
  /// Writes a page. Text becomes a simple html page, an empty one removes the page.
  /// </summary>
  public async Task Write(string folder, string name, string title, string language, string content, CancellationToken cancellationToken)
  {
    var path = Path.Combine(folder, $"{name}.html");
    if (content.Length == 0)
    {
      File.Delete(path);
      return;
    }

    await files.Write(path, content.StartsWith('<') ? content : Page(title, language, content), StepExecutor.DefaultOwner, "644", cancellationToken);
  }

  private static string Page(string title, string language, string text)
  {
    var paragraphs = WebUtility.HtmlEncode(text.ReplaceLineEndings("\n")).Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(paragraph => paragraph.Replace("\n", "<br>\n"));
    return $$"""
      <!DOCTYPE html>
      <html lang="{{language}}">
      <head>
      <meta charset="utf-8">
      <meta name="viewport" content="width=device-width, initial-scale=1">
      <meta name="color-scheme" content="light dark">
      {{Marker}}
      <title>{{WebUtility.HtmlEncode(title)}}</title>
      <style>body { max-width: 45rem; margin: 0 auto; padding: 1rem; font-family: system-ui, sans-serif; line-height: 1.5; overflow-wrap: anywhere; }</style>
      </head>
      <body>
      <h1>{{WebUtility.HtmlEncode(title)}}</h1>
      {{Start}}{{string.Join("</p>\n<p>", paragraphs)}}{{End}}
      </body>
      </html>

      """.ReplaceLineEndings("\n");
  }
}
