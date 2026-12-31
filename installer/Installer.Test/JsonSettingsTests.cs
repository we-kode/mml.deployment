using Mml.Installer.Configuration;

namespace Mml.Installer.Test;

public class JsonSettingsTests
{
  [Fact]
  public void SetKeepsTypesAndCreatesSections()
  {
    var settings = JsonSettings.Parse("{ /* comment */ \"Records\": { \"MaxCoverSizeMb\": 8 }, \"Items\": [ { \"Id\": \"a\" } ], }");

    settings.Set("records:maxCoverSizeMb", "9");
    settings.Set("Items:0:Id", "b");
    settings.Set("Connection:ServerName", "ü.example.com");

    var text = settings.ToString();
    Assert.Contains("\"MaxCoverSizeMb\": 9", text);
    Assert.Contains("\"Id\": \"b\"", text);
    Assert.Contains("\"ServerName\": \"ü.example.com\"", text);
  }

  [Fact]
  public void RenameKeepsOrderAndExistingTarget()
  {
    var settings = JsonSettings.Parse("{ \"MassTransit\": { \"Host\": \"a\" }, \"Last\": 1 }");
    settings.Rename("MassTransit", "MessageBus");
    settings.Rename("Last", "MessageBus");
    Assert.Equal("a", settings.Get("MessageBus:Host"));
    Assert.Equal("1", settings.Get("Last"));
    Assert.True(settings.ToString().IndexOf("MessageBus") < settings.ToString().IndexOf("Last"));
  }

  [Fact]
  public void RemoveIgnoresMissingValues()
  {
    var settings = JsonSettings.Parse("{ \"TLS\": { \"Cert\": \"a\" } }");
    settings.Remove("Missing:Value");
    settings.Remove("TLS");
    Assert.Null(settings.Get("TLS:Cert"));
  }
}
