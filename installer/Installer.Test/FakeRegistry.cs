using System.Net;
using System.Text;

namespace Mml.Installer.Test;

/// <summary>
/// Answers like Docker Hub without internet.
/// </summary>
internal sealed class FakeRegistry : HttpMessageHandler
{
  public Dictionary<string, string> Answers { get; } = [];

  public void Tags(string repository, params string[] names) => Answers[$"/v2/repositories/{repository}/tags"] = $$"""{ "results": [{{string.Join(',', names.Select(name => $$"""{ "name": "{{name}}" }"""))}}] }""";

  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
    Answers.TryGetValue(request.RequestUri!.AbsolutePath, out var answer)
      ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") })
      : Task.FromException<HttpResponseMessage>(new HttpRequestException("offline"));
}
