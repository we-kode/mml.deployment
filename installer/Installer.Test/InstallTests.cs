using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Mml.Installer.Commands;
using Mml.Installer.Operations;

namespace Mml.Installer.Test;

public sealed class InstallTests : IDisposable
{
  private const string AppKey = "11111111-2222-3333-4444-555555555555";
  private readonly TestInstallation installation = new("4.1.0");

  public InstallTests()
  {
    // Like a server without an installation.
    File.Delete(Path.Combine(installation.Folder, ".env"));
    File.Delete(Path.Combine(installation.Folder, "db/data/PG_VERSION"));
    installation.Commands.Answer = command => command.Contains("default.appsettings.json") ? new CommandResult(0, """{ "ApiClients": [ {} ], "ApiClient": {}, "OpenId": {}, "MessageBus": {}, "ConnectionStrings": {} }""", string.Empty) : null;
  }

  public void Dispose() => installation.Dispose();

  [Fact]
  public async Task EverythingIsCreatedAutomaticallyByDefault()
  {
    await Prepare(("tls", "acme"), ("acmeTerms", "true"));

    var env = installation.Read(".env");
    Assert.Contains("\nACME_DOMAIN=mml.example.com\n", env);
    Assert.Contains("\nHTTP_PORT=8380\n", env);
    Assert.Contains("\nPROXY_TLS=true\n", env);
    Assert.Contains("\nSIGN_SECRET_FILE=./identity/sign.secret\n", env);
    Assert.DoesNotContain("\nLIVESTREAM_KEY_SECRET_FILE=", env);
    Assert.All(new[] { "identity/sign.secret", "identity/encrypt.secret", "media/federation.secret" }, file => Assert.Equal(32, Convert.FromBase64String(installation.Read(file)).Length));
    Assert.Equal("postgres", installation.Read("db/secrets/user"));
  }

  [Fact]
  public async Task OwnNamesAndKeysAreStoredEverywhere()
  {
    await Prepare(("tls", "false"), ("passwordMode", "own"), ("rootUser", "root"), ("identityDatabase", "iddb"), ("identityUser", "iduser"), ("mediaDatabase", "meddb"), ("mediaUser", "meduser"), ("messageBusUser", "Bus.1"),
      ("keyMode", "own"), ("adminAppKey", AppKey), ("signSecret", "own-signing-secret"), ("livestreamSecret", "own-livestream-secret"));

    Assert.Equal("root", installation.Read("db/secrets/user"));
    Assert.StartsWith("IDENTITY_DB=iddb\nIDENTITY_USR=iduser\n", installation.Read("db/config/identity.conf"));
    Assert.StartsWith("MEDIA_DB=meddb\nMEDIA_USR=meduser\n", installation.Read("db/config/media.conf"));
    Assert.Contains("default_user = Bus.1\n", installation.Read("mbus/rabbitmq.conf"));
    var media = installation.Read("media/appsettings.json");
    Assert.Contains("Database=meddb;User Id=meduser;", media);
    Assert.Contains("Bus.1", media);
    Assert.Contains(AppKey, media);
    Assert.Contains(AppKey, installation.Read("identity/appsettings.json"));
    Assert.Equal("own-signing-secret", installation.Read("identity/sign.secret"));
    Assert.Equal("own-livestream-secret", installation.Read("media/livestream.secret"));
    Assert.Contains("\nLIVESTREAM_KEY_SECRET_FILE=./media/livestream.secret\n", installation.Read(".env"));
  }

  [Fact]
  public async Task NamesEnteredBeforeAreIgnoredInTheAutomaticMode()
  {
    await Prepare(("tls", "false"), ("passwordMode", "auto"), ("rootUser", "root"), ("keyMode", "auto"), ("adminAppKey", AppKey));
    Assert.Equal("postgres", installation.Read("db/secrets/user"));
    Assert.DoesNotContain(AppKey, installation.Read("identity/appsettings.json"));
  }

  [Theory]
  [InlineData("identityUser", "media")]
  [InlineData("mediaDatabase", "identity")]
  [InlineData("identityDatabase", "template1")]
  [InlineData("rootUser", "pg_root")]
  [InlineData("mediaUser", "Upper")]
  public async Task NamesTheDatabaseCanNotUseAreRefused(string key, string value)
  {
    var plan = await Plan(("passwordMode", "own"), (key, value));
    Assert.Contains(plan.Errors.Keys, error => error == key || (key == "identityUser" && error == "mediaUser"));
  }

  [Theory]
  [InlineData("192.168.1.2")]
  [InlineData("server:5050")]
  public async Task LetsEncryptNeedsAPublicDomain(string address)
  {
    var plan = await Plan(("tls", "acme"), ("acmeTerms", "true"), ("address", address));
    Assert.Contains("address", plan.Errors.Keys);
  }

  [Fact]
  public async Task LetsEncryptNeedsTheConsent() => Assert.Contains("acmeTerms", (await Plan(("tls", "acme"))).Errors.Keys);

  [Fact]
  public async Task SecretsAreNotSentBack()
  {
    var plan = await Plan(("keyMode", "own"), ("signSecret", "own-signing-secret"));
    Assert.DoesNotContain("own-signing-secret", plan.Values.Values);
  }

  [Fact]
  public async Task UploadedCertificateIsOfferedAndUsed()
  {
    var (certificate, key) = Certificate("mml.example.com");
    var name = await installation.Certificates.Import(certificate, key, null, default);
    Assert.Equal("mml.example.com", name);
    await Prepare(("tls", "true"));
    Assert.Contains("\nCERT_NAME=mml.example.com\n", installation.Read(".env"));
    Assert.True(installation.Certificates.Fits(name, "mml.example.com"));
    Assert.False(installation.Certificates.Fits(name, "other.example.com"));
  }

  [Theory]
  [InlineData("")]
  [InlineData("-")]
  [InlineData("mml..example.com")]
  [InlineData(":5050")]
  public async Task PlanWorksWithACertificateAndWithoutAValidAddress(string address)
  {
    var (certificate, key) = Certificate("mml.example.com");
    await installation.Certificates.Import(certificate, key, null, default);
    foreach (var tls in new[] { "true", "acme", "false" })
    {
      Assert.Contains("address", (await Plan(("tls", tls), ("address", address))).Errors.Keys);
    }

    Assert.NotEmpty((await installation.Install.Plan(TestInstallation.Request("install"), await installation.Context(), default)).Errors);
  }

  [Fact]
  public async Task FilesWhichDoNotBelongTogetherAreRefused()
  {
    var exception = await Assert.ThrowsAsync<InstallerException>(() => installation.Certificates.Import(Certificate("a.example.com").Certificate, Certificate("a.example.com").Key, null, default));
    Assert.Equal("error.certificateFiles", exception.Key);
  }

  [Fact]
  public async Task CertificatesOfCertbotAreCopiedAfterEveryRenewal()
  {
    var (certificate, key) = Certificate("mml.example.com");
    var live = Directory.CreateDirectory(Path.Combine(installation.Folder, "letsencrypt/live/mml.example.com")).FullName;
    File.WriteAllText(Path.Combine(live, "fullchain.pem"), certificate);
    File.WriteAllText(Path.Combine(live, "privkey.pem"), key);

    await Prepare(("tls", "true"));
    Assert.Contains("\nCERT_NAME=mml.example.com\n", installation.Read(".env"));
    Assert.Equal(key, installation.Read("certs/mml.example.com.key"));
    Assert.Contains("nginx -s reload", installation.Read("letsencrypt/renewal-hooks/deploy/my-media-lib.sh"));
  }

  [Fact]
  public async Task TextBecomesAPageWithoutMarkup()
  {
    await Prepare(("tls", "false"), ("privacy", "First <b>line</b>\nsecond\n\nNext"), ("legal", "<html>own</html>"));
    Assert.Contains("<p>First &lt;b&gt;line&lt;/b&gt;<br>\nsecond</p>\n<p>Next</p>", installation.Read("proxy/staticfiles/privacy.html"));
    Assert.Equal("<html>own</html>", installation.Read("proxy/staticfiles/legal.html"));
    Assert.Equal("First <b>line</b>\nsecond\n\nNext", InformationPages.Read(Path.Combine(installation.Folder, "proxy/staticfiles"), "privacy"));
  }

  [Fact]
  public async Task PagesAreChangedAndRemovedLater()
  {
    await Prepare(("tls", "false"), ("privacy", "Old"), ("legal", "Legal"));
    var plan = await installation.Pages.Plan(TestInstallation.Request("pages", ("privacy", "New"), ("legal", "")), await installation.Context(), default);
    Assert.Equal(["backup", "page/privacy", "page/legal"], plan.Steps.Select(step => step.Id));
    foreach (var step in plan.Steps.Skip(1))
    {
      await step.Run(default);
    }

    Assert.Contains("<p>New</p>", installation.Read("proxy/staticfiles/privacy.html"));
    Assert.False(File.Exists(Path.Combine(installation.Folder, "proxy/staticfiles/legal.html")));
  }

  private async Task<OperationPlan> Plan(params (string Key, string Value)[] answers)
  {
    var all = new Dictionary<string, string> { ["instance"] = "test", ["address"] = "mml.example.com", ["port"] = "8351", ["acmePort"] = "8380", ["adminUser"] = "admin", ["adminPassword"] = "long enough password" };
    foreach (var (key, value) in answers)
    {
      all[key] = value;
    }

    return await installation.Install.Plan(new OperationRequest { Kind = "install", Answers = all }, await installation.Context(), default);
  }

  private async Task Prepare(params (string Key, string Value)[] answers)
  {
    var plan = await Plan(answers);
    Assert.Empty(plan.Errors);
    await plan.Steps.Single(step => step.Id == "files").Run(default);
  }

  private static (string Certificate, string Key) Certificate(string domain)
  {
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest($"CN={domain}", key, HashAlgorithmName.SHA256);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName(domain);
    request.CertificateExtensions.Add(names.Build());
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    return (certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
  }
}
