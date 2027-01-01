using Mml.Installer.Terminal;

namespace Mml.Installer.Test;

public class ArgumentsTests
{
  [Fact]
  public void AnswersAndServicesAreRead()
  {
    var arguments = Arguments.Parse(["update", "--service", "media", "--answers", "-", "--set", "a=b=c", "--yes"], new StringReader("{\"port\":5050,\"livestreams\":true}"));
    Assert.Equal("update", arguments.Command);
    Assert.Equal("5050", arguments.Answers["port"]);
    Assert.Equal("true", arguments.Answers["livestreams"]);
    Assert.Equal("b=c", arguments.Answers["a"]);
    Assert.Equal("true", arguments.Answers["service:media"]);
    Assert.Equal("false", arguments.Answers["service:identity"]);
    Assert.True(arguments.Yes);
  }

  [Theory]
  [InlineData("--unknown")]
  [InlineData("--port", "x")]
  [InlineData("--set", "a")]
  [InlineData("--service", "unknown")]
  [InlineData("--answers", "-")]
  public void InvalidArgumentsAreRefused(params string[] values) => Assert.Equal("error.argument", Assert.Throws<InstallerException>(() => Arguments.Parse(["update", .. values], new StringReader("no json"))).Key);
}
