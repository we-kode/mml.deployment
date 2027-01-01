using Mml.Installer.Operations;

namespace Mml.Installer.Test;

public sealed class PasswordTests : IDisposable
{
  private readonly TestInstallation installation = new();

  public void Dispose() => installation.Dispose();

  [Fact]
  public async Task PasswordsAreCreatedAutomaticallyByDefault()
  {
    await Renew();
    var changed = CredentialStore.Read((await installation.Context()).Installation!);
    string[] all = [changed.Root.Password, .. changed.Databases.Values.Select(account => account.Password), changed.Cache, changed.MessageBus["identity"].Password];
    Assert.Equal(5, all.Distinct().Count());
    Assert.All(all, password => Assert.Matches("^[0-9a-f]{48}$", password));
  }

  [Fact]
  public async Task EnteredPasswordsAreStoredEverywhere()
  {
    await Renew(("passwordMode", "own"), ("rootPassword", "own-root-pass"), ("identityPassword", "own-identity-pass"), ("cachePassword", "own-cache-pass"), ("messageBusPassword", "own-bus-pass"));

    Assert.Equal("own-root-pass", installation.Read("db/secrets/password"));
    Assert.Contains("IDENTITY_PW=own-identity-pass\n", installation.Read("db/config/identity.conf"));
    Assert.Equal("# requirepass old\nrequirepass own-cache-pass\nappendonly no\n", installation.Read("cache/redis.conf"));
    Assert.Contains("default_pass = own-bus-pass\n", installation.Read("mbus/rabbitmq.conf"));
    var identity = installation.Read("identity/appsettings.json");
    Assert.Contains("User Id=identity;Password=own-identity-pass;", identity);
    Assert.Contains("cache:6379,password=own-cache-pass,ssl=false", identity);
    Assert.Contains("own-bus-pass", installation.Read("media/appsettings.json"));
    Assert.DoesNotContain("media-secret", installation.Read("media/appsettings.json"));
  }

  [Fact]
  public async Task OnlySelectedPasswordsAreChanged()
  {
    await Renew(("renewDatabase", "false"), ("renewMessageBus", "false"));
    var changed = CredentialStore.Read((await installation.Context()).Installation!);
    Assert.Equal("root-secret", changed.Root.Password);
    Assert.Equal(new Account("bus", "bus-secret"), changed.MessageBus["media"]);
    Assert.NotEqual("cache-secret", changed.Cache);
  }

  [Fact]
  public async Task UsersAreRenamedEverywhere()
  {
    installation.Commands.Answer = command => command.Contains("list_users") ? new Commands.CommandResult(0, "bus\t[administrator]\n", string.Empty) : null;
    await Renew(("passwordMode", "own"), ("rootUser", "root"), ("identityUser", "id_user"), ("messageBusUser", "mml.bus"));

    Assert.Equal("root", installation.Read("db/secrets/user"));
    Assert.Contains("IDENTITY_USR=id_user\n", installation.Read("db/config/identity.conf"));
    Assert.Contains("User Id=id_user;", installation.Read("identity/appsettings.json"));
    Assert.Contains("User Id=media;", installation.Read("media/appsettings.json"));
    Assert.Contains("default_user = mml.bus\n", installation.Read("mbus/rabbitmq.conf"));
    var commands = installation.Commands.Commands;
    Assert.Contains(commands, command => command.EndsWith("add_user -- mml.bus"));
    Assert.True(commands.FindIndex(command => command.EndsWith("delete_user -- bus")) > commands.FindIndex(command => command.Contains("set_permissions")));
    // The connection of the old root user can not rename itself.
    Assert.Equal(["postgres", "postgres", "mml_installer", "root"], commands.Where(command => command.Contains("PGPASSWORD; exec psql")).Select(command => command.Split(' ')[^1]));
  }

  [Theory]
  [InlineData("identityUser", "media")]
  [InlineData("rootUser", "identity")]
  [InlineData("mediaUser", "Bad Name")]
  public async Task UsedNamesAreRefused(string key, string value)
  {
    var plan = await installation.Passwords.Plan(TestInstallation.Request("passwords", ("passwordMode", "own"), (key, value)), await installation.Context(), default);
    Assert.Contains(key, plan.Errors.Keys);
  }

  [Fact]
  public async Task PasswordsAreNeverPartOfACommand()
  {
    await Renew(("passwordMode", "own"), ("rootPassword", "own-root-pass"), ("messageBusPassword", "own-bus-pass"));
    Assert.DoesNotContain(installation.Commands.Commands, command => command.Contains("own-") || command.Contains("-secret"));
  }

  [Theory]
  [InlineData("short")]
  [InlineData("with space 123")]
  [InlineData("semi;colon;123")]
  [InlineData("quote'quote'1")]
  [InlineData("-starts-with-hyphen")]
  public async Task PasswordsTheConfigurationCanNotStoreAreRefused(string password)
  {
    var request = TestInstallation.Request("passwords", ("passwordMode", "own"), ("rootPassword", password));
    var plan = await installation.Passwords.Plan(request, await installation.Context(), default);
    Assert.Contains("rootPassword", plan.Errors.Keys);
    Assert.DoesNotContain(password, plan.Values.Values);
  }

  private async Task Renew(params (string Key, string Value)[] answers)
  {
    var plan = await installation.Passwords.Plan(TestInstallation.Request("passwords", answers), await installation.Context(), default);
    Assert.Empty(plan.Errors);
    foreach (var step in plan.Steps.Where(step => step.Id is "prepare" or "accounts" or "files" or "finish"))
    {
      await step.Run(default);
    }
  }
}
