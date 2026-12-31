using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mml.Installer.Commands;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;
using Mml.Installer.Web;

namespace Mml.Installer.Operations;

/// <summary>
/// Installs the backend on a new server.
/// </summary>
public sealed partial class InstallOperation(Catalog catalog, DockerClient docker, HostFiles files, DeploymentFiles deployment, StepExecutor executor, DatabaseClient database, HealthCheck health, CertificateStore certificates, InformationPages pages, InstallerOptions options) : IOperation
{
  private static readonly Dictionary<string, string> PasswordFields = new()
  {
    ["database"] = "rootPassword",
    ["identityDatabase"] = "identityPassword",
    ["mediaDatabase"] = "mediaPassword",
    ["cache"] = "cachePassword",
    ["messageBus"] = "messageBusPassword"
  };
  private static readonly Dictionary<string, string> NameFields = new()
  {
    ["rootUser"] = "rootUser",
    ["identityName"] = "identityDatabase",
    ["identityUser"] = "identityUser",
    ["mediaName"] = "mediaDatabase",
    ["mediaUser"] = "mediaUser",
    ["messageBusUser"] = "messageBusUser"
  };
  private static readonly string[] KeyFields = ["signSecret", "encryptSecret", "federationSecret", "livestreamSecret", "adminAppKey", "appKey", "clientId", "clientSecret"];
  private static readonly string[] ReservedDatabases = ["postgres", "template0", "template1"];
  private const string RedisOwner = "999:999";
  private string Folder => options.Folder;
  private string SecretsPath => Path.Combine(Folder, ".installer", "secrets.json");

  /// <inheritdoc/>
  public string Kind => "install";

  /// <inheritdoc/>
  public async Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var unfinished = File.Exists(SecretsPath);
    if (context.Installation is not null && !unfinished)
    {
      throw new InstallerException("error.alreadyInstalled", context.Installation.Folder);
    }

    var available = certificates.Options();
    List<Field> fields = [.. catalog.Install.Select(field => field.Key switch
    {
      "certificate" => field with { Options = available, Default = available.FirstOrDefault()?.Value ?? string.Empty },
      "tls" when available.Count > 0 => field with { Default = "true" },
      _ => field
    })];
    var answers = Fields.Complete(fields, new Dictionary<string, string>(), request.Answers);
    var errors = Fields.Validate(fields, answers, null, context);
    var host = answers["address"].Split(':')[0];
    if (!errors.ContainsKey("address") && Uri.CheckHostName(host) == UriHostNameType.Unknown)
    {
      errors["address"] = context.Text("field.invalid");
    }

    if (answers["tls"] == "acme" && !errors.ContainsKey("address") && (!host.Contains('.') || IPAddress.TryParse(host, out _)))
    {
      errors["address"] = context.Text("install.acmeDomain");
    }

    if (answers["passwordMode"] == "own")
    {
      CheckNames(answers, errors, context);
    }

    if (answers["tls"] == "true" && available.Count == 0)
    {
      errors["certificate"] = context.Text("install.noCertificate", Path.Combine(Folder, "certs"));
    }

    if (!unfinished && !errors.ContainsKey("port") && !IsFree(int.Parse(answers["port"])))
    {
      errors["port"] = context.Text("install.portUsed", answers["port"]);
    }

    if (answers["tls"] == "acme" && !errors.ContainsKey("acmePort"))
    {
      if (answers["acmePort"] == answers["port"] || (!unfinished && !IsFree(int.Parse(answers["acmePort"]))))
      {
        errors["acmePort"] = context.Text("install.portUsed", answers["acmePort"]);
      }
    }

    if (RuntimeInformation.OSArchitecture != Architecture.X64)
    {
      errors[string.Empty] = context.Text("install.architecture");
    }

    return new OperationPlan
    {
      Fields = fields,
      Values = answers.Where(answer => fields.First(field => field.Key == answer.Key).Type != "password").ToDictionary(),
      Errors = errors,
      Notes = Notes(context, answers, errors.ContainsKey("address") ? null : host),
      Steps =
      [
        new PlannedStep("files", context.Text("install.files"), token => Prepare(context, answers, token)),
        new PlannedStep("images", context.Text("install.images"), token => Images(context, token)),
        new PlannedStep("database", context.Text("install.database"), token => StartDatabase(context, token)),
        new PlannedStep("start", context.Text("install.start"), token => docker.Compose(context.Manageable, ["up", "-d"], token)),
        .. answers["tls"] == "acme" ? [new PlannedStep("certificate", context.Text("install.certificate", host), token => WaitForCertificate(context, token), "setup/backend/certificates-and-keys#automatic-certificate")] : Array.Empty<PlannedStep>(),
        new PlannedStep("check", context.Text("step.check"), token => health.Wait(context, token)),
        new PlannedStep("admin", context.Text("install.admin"), token => CreateAdmin(context, answers, token), "setup/backend/start-and-first-admin"),
        new PlannedStep("finish", context.Text("install.finish"), token => Finish(context, answers, token))
      ]
    };
  }

  private List<Note> Notes(OperationContext context, Dictionary<string, string> answers, string? host)
  {
    var address = LocalNetwork.Addresses().FirstOrDefault() ?? "127.0.0.1";
    var port = answers["address"].Split(':').ElementAtOrDefault(1) ?? "443";
    List<Note> notes = [new Note(context.Text("install.folder", Folder))];
    if (answers["tls"] == "false")
    {
      notes.Add(new Note(context.Text("install.proxyNote", answers["address"], $"{address}:{answers["port"]}"), "setup/backend/operations#ssl-termination-at-an-external-proxy"));
      return notes;
    }

    notes.Add(new Note(context.Text("install.forward", port, $"{address}:{answers["port"]}"), "setup/backend/prepare-server"));
    if (answers["tls"] == "acme")
    {
      notes.Add(new Note(context.Text("install.forwardAcme", $"{address}:{answers["acmePort"]}"), "setup/backend/certificates-and-keys#automatic-certificate"));
    }
    else if (host is not null && answers["certificate"].Length > 0 && !certificates.Fits(answers["certificate"], host))
    {
      notes.Add(new Note(context.Text("install.certificateOther", host), "setup/backend/certificates-and-keys#ssltls"));
    }

    return notes;
  }

  private static void CheckNames(Dictionary<string, string> answers, Dictionary<string, string> errors, OperationContext context)
  {
    HashSet<string> users = [];
    foreach (var user in new[] { "rootUser", "identityUser", "mediaUser" }.Where(user => !users.Add(answers[user])))
    {
      errors.TryAdd(user, context.Text("install.nameUsed"));
    }

    // PostgreSQL creates a database with the name of the root user.
    HashSet<string> databases = [.. ReservedDatabases, answers["rootUser"]];
    foreach (var database in new[] { "identityDatabase", "mediaDatabase" }.Where(database => !databases.Add(answers[database])))
    {
      errors.TryAdd(database, context.Text("install.nameUsed"));
    }
  }

  private async Task WaitForCertificate(OperationContext context, CancellationToken cancellationToken)
  {
    if (context.Resuming)
    {
      // The admin solved the problem, so the proxy asks again immediately.
      File.Delete(In("proxy/logs/error.log"));
      await docker.Compose(context.Manageable, ["up", "-d", "--no-deps", "--force-recreate", Services.Containers["proxy"]], cancellationToken);
    }

    await health.WaitForCertificate(context, cancellationToken);
  }

  private async Task Prepare(OperationContext context, Dictionary<string, string> answers, CancellationToken cancellationToken)
  {
    var secrets = await Secrets(answers, cancellationToken);
    const string owner = StepExecutor.DefaultOwner;
    foreach (var folder in new[] { "certs", "db", "db/secrets", "db/config", "mbus", "proxy", "proxy/logs", "proxy/staticfiles", "identity", "identity/secrets", "media", "media/secrets" })
    {
      await files.CreateFolder(In(folder), owner, folder.Contains("secrets") || folder == "db/config" ? "700" : "755", cancellationToken);
    }

    await files.CreateFolder(In("db/data"), owner, "700", cancellationToken);
    await files.CreateFolder(In("media/livestream-key"), owner, "700", cancellationToken);
    await files.CreateFolder(In("cache"), RedisOwner, "755", cancellationToken);
    await files.CreateFolder(Path.GetFullPath(Path.Combine(Folder, answers["records"])), owner, "755", cancellationToken);
    await executor.TrustCertificates(In("certs/ca-certificates.crt"), owner, cancellationToken);

    var env = EnvFile.Parse(catalog.Template(".env"));
    var certificate = answers["tls"] == "true" ? await certificates.Use(answers["certificate"], null, cancellationToken) : string.Empty;
    foreach (var (key, value) in Variables(answers, certificate))
    {
      env.Set(key, value);
    }

    foreach (var (variable, secret, path) in new[] { ("SIGN_SECRET_FILE", "signSecret", "identity/sign.secret"), ("ENCRYPT_SECRET_FILE", "encryptSecret", "identity/encrypt.secret"), ("FEDERATION_KEY_SECRET_FILE", "federationSecret", "media/federation.secret"), ("LIVESTREAM_KEY_SECRET_FILE", "livestreamSecret", "media/livestream.secret") })
    {
      if (secrets[secret].Length > 0)
      {
        await files.Write(In(path), secrets[secret], owner, "600", cancellationToken);
        env.Set(variable, $"./{path}");
      }
    }

    foreach (var page in InformationPages.Names.Where(page => answers[page].Length > 0))
    {
      await pages.Write(In("proxy/staticfiles"), page, catalog.Install.First(field => field.Key == page).Label.In(context.Language), context.Language, answers[page], cancellationToken);
    }

    await files.Write(In(".env"), env.ToString(), "0:0", "600", cancellationToken);
    await files.Write(In("db/secrets/user"), secrets["rootUser"], owner, "600", cancellationToken);
    await files.Write(In("db/secrets/password"), secrets["database"], owner, "600", cancellationToken);
    await files.Write(In("db/config/identity.conf"), $"IDENTITY_DB={secrets["identityName"]}\nIDENTITY_USR={secrets["identityUser"]}\nIDENTITY_PW={secrets["identityDatabase"]}\n", owner, "600", cancellationToken);
    await files.Write(In("db/config/media.conf"), $"MEDIA_DB={secrets["mediaName"]}\nMEDIA_USR={secrets["mediaUser"]}\nMEDIA_PW={secrets["mediaDatabase"]}\n", owner, "600", cancellationToken);
    await files.Write(In("db/mml-postgres.conf"), catalog.Template("db/mml-postgres.default.conf"), owner, "644", cancellationToken);
    await files.Write(In("cache/redis.conf"), RedisPassword().Replace(catalog.Template("cache/default.redis.conf"), $"requirepass {secrets["cache"]}"), RedisOwner, "600", cancellationToken);
    await files.Write(In("mbus/enabled_plugins"), catalog.Template("mbus/enabled_plugins"), owner, "644", cancellationToken);
    await files.Write(In("mbus/rabbitmq.conf"), $"{catalog.Template("mbus/default.rabbitmq.conf").TrimEnd()}\n\ndefault_user = {secrets["messageBusUser"]}\ndefault_pass = {secrets["messageBus"]}\n", owner, "600", cancellationToken);

    context.Installation = new Installation { Folder = Folder, EnvPath = In(".env"), Env = env, Manageable = true };
    await deployment.Copy(context.Installation, new Dictionary<string, string>(), cancellationToken);
    if ((await docker.Try(["network", "inspect", "wekode.mml"], cancellationToken: cancellationToken)).ExitCode != 0)
    {
      await docker.Run(["network", "create", "wekode.mml"], cancellationToken: cancellationToken);
    }

    foreach (var service in Services.Applications)
    {
      await WriteAppSettings(service, answers["address"], secrets, cancellationToken);
    }
  }

  private Dictionary<string, string> Variables(Dictionary<string, string> answers, string certificate)
  {
    var livestreams = answers["livestreams"] == "true";
    var variables = new Dictionary<string, string>(catalog.Latest.Images)
    {
      ["INSTANCE"] = answers["instance"],
      ["VOL_CERTS"] = "./certs",
      ["CERT_NAME"] = certificate,
      ["POSTGRES_IMAGE"] = $"pgvector/pgvector:pg{catalog.Latest.PostgresMajor}",
      ["SECRETS_VOL"] = "./db/secrets",
      ["POSTGRES_PASSWORD_FILE"] = "password",
      ["POSTGRES_USER_FILE"] = "user",
      ["PG_CONFIG_VOL"] = "./db/mml-postgres.conf",
      ["PGDATA_VOL"] = "./db/data",
      ["DB_CONFIG_VOL"] = "./db/config",
      ["CONFIG_PATH"] = "./cache",
      ["ENABLED_PLUGINS_FILE"] = "./mbus/enabled_plugins",
      ["CONFIG_FILE"] = "./mbus/rabbitmq.conf",
      ["IDENTITY_APPSETTINGS"] = "./identity/appsettings.json",
      ["IDENTITY_SECRETS_PATH"] = "./identity/secrets",
      ["MEDIA_APPSETTINGS"] = "./media/appsettings.json",
      ["MEDIA_SECRETS_PATH"] = "./media/secrets",
      ["VOL_RECORDS"] = answers["records"],
      ["CONF_TEMPLATE"] = "./proxy",
      ["PROXY_LOGS"] = "./proxy/logs",
      ["PROXY_TLS"] = answers["tls"] == "false" ? "false" : "true",
      ["SSL_PORT"] = answers["port"],
      // TLS ends at the reverse proxy, the services are only reachable inside the docker network.
      ["IDENTITY_API_ADDRESS"] = "http://wekode.mml.identity",
      ["MEDIA_API_ADDRESS"] = "http://wekode.mml.media"
    };
    if (answers["tls"] == "acme")
    {
      variables["ACME_DOMAIN"] = answers["address"].Split(':')[0];
      variables["HTTP_PORT"] = answers["acmePort"];
      if (answers["acmeEmail"].Length > 0)
      {
        variables["ACME_EMAIL"] = answers["acmeEmail"];
      }
    }

    if (answers["tls"] == "false" && answers["trustedProxy"].Length > 0)
    {
      variables["TRUSTED_PROXY"] = answers["trustedProxy"];
    }

    if (answers["backupPath"].Length > 0)
    {
      variables["BACKUP_PATH"] = answers["backupPath"];
    }

    if (livestreams)
    {
      variables["COMPOSE_PROFILES"] = "livestreams";
      variables["LIVESTREAM_HOSTS"] = answers["livestreamHosts"];
    }

    return variables;
  }

  private async Task WriteAppSettings(string service, string address, IReadOnlyDictionary<string, string> secrets, CancellationToken cancellationToken)
  {
    var version = catalog.Latest.Images[Services.VersionVariables[service]];
    var image = Services.ApplicationImage(service, version);
    await docker.Pull(image, cancellationToken);
    var settings = JsonSettings.Parse(await docker.Run(["run", "--rm", "--network", "none", "--entrypoint", "cat", image, $"/app/{service}/default.appsettings.json"], cancellationToken: cancellationToken));
    settings.Set("ADMIN_APP_KEY", secrets["adminAppKey"]);
    settings.Set("APP_KEY", secrets["appKey"]);
    settings.Remove("TLS");
    settings.Set("OpenId:Issuer", $"https://{address}/");
    settings.Set("MessageBus:User", secrets["messageBusUser"]);
    settings.Set("MessageBus:Password", secrets["messageBus"]);
    if (service == "identity")
    {
      settings.Set("ConnectionStrings:IdentityConnection", $"Server=wekode.mml.db;Port=5432;Database={secrets["identityName"]};User Id={secrets["identityUser"]};Password={secrets["identityDatabase"]};");
      settings.Set("ConnectionStrings:DistributedCache", $"wekode.mml.cache:6379,password={secrets["cache"]}");
      settings.Set("ApiClients:0:ClientId", secrets["clientId"]);
      settings.Set("ApiClients:0:ClientSecret", secrets["clientSecret"]);
    }
    else
    {
      settings.Set("ConnectionStrings:MediaConnection", $"Server=wekode.mml.db;Port=5432;Database={secrets["mediaName"]};User Id={secrets["mediaUser"]};Password={secrets["mediaDatabase"]};");
      settings.Set("ApiClient:ClientId", secrets["clientId"]);
      settings.Set("ApiClient:ClientSecret", secrets["clientSecret"]);
    }

    await files.Write(In($"{service}/appsettings.json"), settings.ToString(), StepExecutor.DefaultOwner, "600", cancellationToken);
  }

  private async Task Images(OperationContext context, CancellationToken cancellationToken)
  {
    var images = await docker.Compose(context.Manageable, ["config", "--images"], cancellationToken);
    foreach (var image in images.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct())
    {
      context.Log(image);
      await docker.Pull(image, cancellationToken);
    }
  }

  private async Task StartDatabase(OperationContext context, CancellationToken cancellationToken)
  {
    await docker.Compose(context.Manageable, ["up", "-d", Services.Containers["db"]], cancellationToken);
    await database.Wait(cancellationToken);
  }

  private async Task CreateAdmin(OperationContext context, Dictionary<string, string> answers, CancellationToken cancellationToken)
  {
    using var input = new MemoryStream(Encoding.UTF8.GetBytes($"{answers["adminUser"]}\n{answers["adminPassword"]}\n"));
    var result = await docker.Try(["exec", "-i", Services.Containers["identity"], "dotnet", "/app/cli/Identity.CLI.dll", "-cs"], input, cancellationToken: cancellationToken);
    if (result.ExitCode != 0 && !result.Output.Contains("already exists"))
    {
      throw new InstallerException("error.command", result.Output.Trim());
    }
  }

  private async Task Finish(OperationContext context, Dictionary<string, string> answers, CancellationToken cancellationToken)
  {
    var secrets = await Secrets(answers, cancellationToken);
    var clients = await docker.Run(["exec", Services.Containers["identity"], "dotnet", "/app/cli/Identity.CLI.dll", "-al"], cancellationToken: cancellationToken);
    context.Results.Add(new ResultValue(context.Text("install.resultAddress"), answers["address"]));
    context.Results.Add(new ResultValue(context.Text("install.resultUser"), answers["adminUser"]));
    context.Results.Add(new ResultValue(context.Text("install.resultClient"), Identifier().Match(clients).Value));
    context.Results.Add(new ResultValue(context.Text("install.resultAdminKey"), secrets["adminAppKey"]));
    context.Results.Add(new ResultValue(context.Text("install.resultAppKey"), secrets["appKey"]));
    try
    {
      await executor.CheckUrl(context.Manageable, $"https://{answers["address"]}/.well-known/openid-configuration", cancellationToken);
    }
    catch (InstallerException)
    {
      // The domain or port forwarding may be set up later. Until then Media can not check logins.
      context.Results.Add(new ResultValue(context.Text("install.resultWarning"), context.Text("install.unreachable", answers["address"])));
    }

    context.Manageable.Remember(catalog.Latest.Version);
    File.Delete(SecretsPath);
  }

  private async Task<Dictionary<string, string>> Secrets(Dictionary<string, string> answers, CancellationToken cancellationToken)
  {
    if (File.Exists(SecretsPath))
    {
      var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(SecretsPath, cancellationToken))!;
      // Names, passwords and keys of an initialized database do not change anymore, even if the installation is started again.
      var entered = File.Exists(In("db/data/PG_VERSION")) ? [] : Entered(answers);
      if (entered.Count > 0)
      {
        entered.ToList().ForEach(value => stored[value.Key] = value.Value);
        await files.Write(SecretsPath, JsonSerializer.Serialize(stored), "0:0", "600", cancellationToken);
      }

      return stored;
    }

    var secrets = PasswordFields.Keys.ToDictionary(name => name, _ => CredentialStore.Generate());
    foreach (var name in new[] { "adminAppKey", "appKey", "clientId", "clientSecret" })
    {
      secrets[name] = new Guid(RandomNumberGenerator.GetBytes(16)).ToString();
    }

    foreach (var name in new[] { "signSecret", "encryptSecret", "federationSecret" })
    {
      secrets[name] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    }

    // Media creates this secret itself in a separate folder.
    secrets["livestreamSecret"] = string.Empty;
    foreach (var (name, field) in NameFields)
    {
      secrets[name] = catalog.Install.First(entry => entry.Key == field).Default;
    }

    foreach (var (name, value) in Entered(answers))
    {
      secrets[name] = value;
    }

    await files.Write(SecretsPath, JsonSerializer.Serialize(secrets), "0:0", "600", cancellationToken);
    return secrets;
  }

  private static Dictionary<string, string> Entered(IReadOnlyDictionary<string, string> answers)
  {
    var fields = answers["passwordMode"] == "own" ? PasswordFields.Concat(NameFields) : [];
    var keys = answers["keyMode"] == "own" ? KeyFields.ToDictionary(key => key, key => key) : [];
    return fields.Concat(keys).Where(field => answers[field.Value].Length > 0).ToDictionary(field => field.Key, field => answers[field.Value]);
  }

  private string In(string path) => Path.GetFullPath(Path.Combine(Folder, path));

  private static bool IsFree(int port)
  {
    try
    {
      using var listener = new TcpListener(IPAddress.Any, port);
      listener.Start();
      return true;
    }
    catch (SocketException)
    {
      return false;
    }
  }

  [GeneratedRegex(@"^requirepass .*$", RegexOptions.Multiline)]
  private static partial Regex RedisPassword();

  [GeneratedRegex(@"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")]
  private static partial Regex Identifier();
}
