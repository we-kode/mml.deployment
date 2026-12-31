using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Discovery;
using Mml.Installer.Operations;

namespace Mml.Installer.Test;

/// <summary>
/// An installation in a temporary folder without Docker.
/// </summary>
internal sealed class TestInstallation : IDisposable
{
  public TestInstallation(string version = "4.0.2", string template = "limit_req_zone changed;")
  {
    Folder = Directory.CreateTempSubdirectory("mml-installer").FullName;
    foreach (var folder in new[] { "db/data", "db/secrets", "db/config", "cache", "mbus", "identity", "media", "proxy" })
    {
      Directory.CreateDirectory(Path.Combine(Folder, folder));
    }

    File.WriteAllText(Path.Combine(Folder, "docker-compose.yml"), TestData.Catalog.Template("docker-compose.yml"));
    File.WriteAllText(Path.Combine(Folder, ".env"), $"INSTANCE=test\nIDENTITY_VERSION={version}\nMEDIA_VERSION={version}\nPGDATA_VOL=./db/data\nSECRETS_VOL=./db/secrets\nPOSTGRES_PASSWORD_FILE=password\nPOSTGRES_USER_FILE=user\nCONF_TEMPLATE=./proxy\nVOL_RECORDS=./media/records\nVOL_CERTS=./certs\nIDENTITY_APPSETTINGS=./identity/appsettings.json\nMEDIA_APPSETTINGS=./media/appsettings.json\nPOSTRES_VERSION=17\nFILE_UPLOAD_LIMIT=100m\nOWN_VALUE=1\nDB_CONFIG_VOL=./db/config\nCONFIG_PATH=./cache\nCONFIG_FILE=./mbus/rabbitmq.conf\n");
    File.WriteAllText(Path.Combine(Folder, "db/config/identity.conf"), "IDENTITY_DB=identity\nIDENTITY_USR=identity\nIDENTITY_PW=identity-secret\n");
    File.WriteAllText(Path.Combine(Folder, "cache/redis.conf"), "# requirepass old\nrequirepass cache-secret\nappendonly no\n");
    File.WriteAllText(Path.Combine(Folder, "mbus/rabbitmq.conf"), "default_user = bus\ndefault_pass = bus-secret\n");
    File.WriteAllText(Path.Combine(Folder, "db/data/PG_VERSION"), "17\n");
    File.WriteAllText(Path.Combine(Folder, "db/secrets/password"), "root-secret\n");
    File.WriteAllText(Path.Combine(Folder, "db/secrets/user"), "postgres");
    File.WriteAllText(Path.Combine(Folder, "identity/appsettings.json"), """{ "ADMIN_APP_KEY": "admin-key-1", "OpenId": { "Issuer": "https://old.example.com/" }, "ConnectionStrings": { "IdentityConnection": "Server=db;Database=identity;User Id=identity;Password=identity-secret;", "DistributedCache": "cache:6379,password=cache-secret,ssl=false" }, "MessageBus": { "User": "bus", "Password": "bus-secret" } }""");
    File.WriteAllText(Path.Combine(Folder, "media/appsettings.json"), """{ "OpenId": { "Issuer": "https://old.example.com/" }, "Records": { "MaxCoverSizeMb": 8 }, "ConnectionStrings": { "MediaConnection": "Server=db;Database=media;User Id=media;Password=media-secret;" }, "MessageBus": { "User": "bus", "Password": "bus-secret" } }""");
    File.WriteAllText(Path.Combine(Folder, "proxy/default.conf.template"), template);

    Options = new InstallerOptions { Folder = Folder, Mounts = [Folder], Image = "installer", LetsEncrypt = Path.Combine(Folder, "letsencrypt"), RootCertificates = Path.Combine(Folder, "docker-compose.yml") };
    var docker = new DockerClient(Commands);
    var database = new DatabaseClient(docker);
    var files = new HostFiles(Commands, Options);
    var finder = new InstallationFinder(Commands, Options);
    var health = new HealthCheck(finder, docker);
    var backups = new BackupStore(database, docker, files);
    var executor = new StepExecutor(docker, database, files, Options);
    var deployment = new DeploymentFiles(TestData.Catalog, files);
    Finder = finder;
    Images = new ImageVersions(new HttpClient(Registry), docker);
    Certificates = new CertificateStore(files, Options);
    Files = files;
    Executor = executor;
    Update = new UpdateOperation(TestData.Catalog, docker, deployment, executor, backups, database, health, Images);
    Postgres = new PostgresOperation(TestData.Catalog, docker, database, backups, files, health, Images);
    Settings = new SettingsOperation(TestData.Catalog, docker, backups, files, Certificates, new RecordFolder(docker, Options), health);
    Guide = new GuideOperation(TestData.Catalog, executor, backups, health);
    Passwords = new PasswordOperation(TestData.Catalog, docker, new CredentialStore(docker, database, files), backups, health);
    Install = new InstallOperation(TestData.Catalog, docker, files, deployment, executor, database, health, Certificates, new InformationPages(files), Options);
    Pages = new PagesOperation(TestData.Catalog, new InformationPages(files), backups);
  }

  public string Folder { get; }
  public FakeCommands Commands { get; } = new();
  public FakeRegistry Registry { get; } = new();
  public ImageVersions Images { get; }
  public PostgresOperation Postgres { get; }
  public InstallerOptions Options { get; }
  public InstallationFinder Finder { get; }
  public HostFiles Files { get; }
  public StepExecutor Executor { get; }
  public UpdateOperation Update { get; }
  public SettingsOperation Settings { get; }
  public GuideOperation Guide { get; }
  public PasswordOperation Passwords { get; }
  public InstallOperation Install { get; }
  public PagesOperation Pages { get; }
  public CertificateStore Certificates { get; }

  public string Read(string path) => File.ReadAllText(Path.Combine(Folder, path));

  public async Task<OperationContext> Context(bool resuming = false) => new(TestData.Catalog, "en") { Installation = await Finder.Find(), Resuming = resuming };

  public static OperationRequest Request(string kind, params (string Key, string Value)[] answers) => new() { Kind = kind, Name = kind == "guide" ? "move-domain" : string.Empty, Answers = answers.ToDictionary(answer => answer.Key, answer => answer.Value) };

  public void Dispose() => Directory.Delete(Folder, true);
}
