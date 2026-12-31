using Mml.Installer.Configuration;

namespace Mml.Installer.Test;

public class EnvFileTests
{
  [Fact]
  public void SetKeepsCommentsAndOrder()
  {
    var env = EnvFile.Parse("## name\nINSTANCE=old\n\n## port\n# SSL_PORT=5050\n#LIMIT=1\nLAST=1\n");

    env.Set("INSTANCE", "new");
    env.Set("SSL_PORT", "443");
    env.Set("ADDED", "x");

    Assert.Equal("## name\nINSTANCE=new\n\n## port\nSSL_PORT=443\n#LIMIT=1\nLAST=1\nADDED=x\n", env.ToString());
  }

  [Theory]
  [InlineData("simple")]
  [InlineData("with space")]
  [InlineData("a#b $c")]
  [InlineData("it's \"$x\" \\ y")]
  [InlineData("/srv/media lib/db")]
  [InlineData("")]
  public void ValuesAreReadAsTheyWereSet(string value)
  {
    var env = EnvFile.Parse(string.Empty);
    env.Set("KEY", value);
    Assert.Equal(value, EnvFile.Parse(env.ToString()).Get("KEY"));
  }

  [Theory]
  [InlineData("KEY=value # comment", "value")]
  [InlineData("KEY='a # b' # comment", "a # b")]
  [InlineData("export KEY = \"x\"", "x")]
  [InlineData("KEY=1\nKEY=2", "2")]
  [InlineData("# KEY=1", null)]
  public void ReadsLikeDockerCompose(string text, string? expected) => Assert.Equal(expected, EnvFile.Parse(text).Get("KEY"));

  [Fact]
  public void LineBreaksCanNotAddVariables() => Assert.Throws<ArgumentException>(() => EnvFile.Parse(string.Empty).Set("KEY", "1\nOTHER=2"));

  [Fact]
  public void RemoveKeepsWindowsLineEndings()
  {
    var env = EnvFile.Parse("A=1\r\nB=2\r\n");
    env.Remove("A");
    Assert.Equal("B=2\r\n", env.ToString());
  }
}
