using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Mml.Installer.Configuration;
using Mml.Installer.Data;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Finds, stores and copies the certificates of the domain.
/// </summary>
public sealed partial class CertificateStore(HostFiles files, InstallerOptions options)
{
  private const string CertbotPrefix = "certbot:";
  private string DefaultFolder => Path.Combine(options.Folder, "certs");
  private string CertbotFolder => Path.Combine(options.LetsEncrypt, "live");

  /// <summary>
  /// Returns the certificates of the installation folder and of certbot on this server.
  /// </summary>
  /// <param name="folder">The folder of the certificates, if it is not the one of a new installation.</param>
  public IReadOnlyList<FieldOption> Options(string? folder = null)
  {
    folder ??= DefaultFolder;
    var own = !Directory.Exists(folder) ? [] : Directory.GetFiles(folder, "*.crt").Where(file => File.Exists(Path.ChangeExtension(file, ".key"))).Select(file => Path.GetFileNameWithoutExtension(file)!).Where(name => Name().IsMatch(name)).Order().ToList();
    var certbot = !Directory.Exists(CertbotFolder) ? [] : Directory.GetDirectories(CertbotFolder).Where(entry => File.Exists(Path.Combine(entry, "fullchain.pem"))).Select(entry => Path.GetFileName(entry)).Where(name => Name().IsMatch(name) && !own.Contains(name)).Order().ToList();
    return [.. own.Select(name => Option(folder, name, name)), .. certbot.Select(name => Option(folder, $"{CertbotPrefix}{name}", $"{name}, certbot"))];
  }

  /// <summary>
  /// Whether a certificate is valid now and belongs to a domain.
  /// </summary>
  public bool Fits(string certificate, string host)
  {
    using var loaded = Load(DefaultFolder, certificate);
    return loaded is null || (loaded.NotAfter > DateTime.Now && loaded.MatchesHostname(host));
  }

  /// <summary>
  /// Stores an uploaded certificate and returns its name.
  /// </summary>
  public async Task<string> Import(string certificate, string key, string? folder, CancellationToken cancellationToken)
  {
    folder ??= DefaultFolder;
    string name;
    try
    {
      using var loaded = X509Certificate2.CreateFromPem(certificate, key);
      name = Unusual().Replace(loaded.GetNameInfo(X509NameType.DnsName, false).Replace("*", "wildcard"), "_").Trim('.');
    }
    catch (Exception ex) when (ex is CryptographicException or ArgumentException)
    {
      throw new InstallerException("error.certificateFiles");
    }

    name = Name().IsMatch(name) ? name : "certificate";
    await files.CreateFolder(folder, StepExecutor.DefaultOwner, "755", cancellationToken);
    await Write(folder, name, certificate, key, cancellationToken);
    return name;
  }

  /// <summary>
  /// Copies a certificate of certbot and every renewed one. Returns the name in the folder of the certificates.
  /// </summary>
  public async Task<string> Use(string certificate, string? folder, CancellationToken cancellationToken)
  {
    folder ??= DefaultFolder;
    if (!certificate.StartsWith(CertbotPrefix))
    {
      return certificate;
    }

    var name = certificate[CertbotPrefix.Length..];
    var source = Path.Combine(CertbotFolder, name);
    await Write(folder, name, await File.ReadAllTextAsync(Path.Combine(source, "fullchain.pem"), cancellationToken), await File.ReadAllTextAsync(Path.Combine(source, "privkey.pem"), cancellationToken), cancellationToken);
    var target = $"{folder}/{name}".Replace("'", "'\\''");
    var hook = $"""
      #!/bin/sh
      # Created by the installer of My Media Lib. Copies the renewed certificate to its reverse proxy.
      set -e
      [ "$(basename "$RENEWED_LINEAGE")" = '{name}' ] || exit 0
      install -m 644 "$RENEWED_LINEAGE/fullchain.pem" '{target}.crt'
      install -m 600 "$RENEWED_LINEAGE/privkey.pem" '{target}.key'
      docker exec {Services.Containers["proxy"]} nginx -s reload

      """.ReplaceLineEndings("\n");
    await files.Write(Path.Combine(options.LetsEncrypt, "renewal-hooks", "deploy", "my-media-lib.sh"), hook, "0:0", "755", cancellationToken);
    return name;
  }

  private async Task Write(string folder, string name, string certificate, string key, CancellationToken cancellationToken)
  {
    await files.Write(Path.Combine(folder, $"{name}.crt"), certificate, StepExecutor.DefaultOwner, "644", cancellationToken);
    await files.Write(Path.Combine(folder, $"{name}.key"), key, StepExecutor.DefaultOwner, "600", cancellationToken);
  }

  private FieldOption Option(string folder, string value, string label)
  {
    using var certificate = Load(folder, value);
    return new FieldOption(value, new LocalizedText { ["en"] = certificate is null ? label : $"{label} ({certificate.NotAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})" });
  }

  private X509Certificate2? Load(string folder, string certificate)
  {
    try
    {
      return X509CertificateLoader.LoadCertificateFromFile(certificate.StartsWith(CertbotPrefix) ? Path.Combine(CertbotFolder, certificate[CertbotPrefix.Length..], "fullchain.pem") : Path.Combine(folder, $"{certificate}.crt"));
    }
    catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
    {
      return null;
    }
  }

  [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]*$")]
  private static partial Regex Name();

  [GeneratedRegex(@"[^A-Za-z0-9._\-]")]
  private static partial Regex Unusual();
}
