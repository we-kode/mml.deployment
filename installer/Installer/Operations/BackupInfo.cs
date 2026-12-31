namespace Mml.Installer.Operations;

/// <summary>
/// The description of a backup.
/// </summary>
/// <param name="Name">The name of its folder.</param>
/// <param name="Created">The time it was created.</param>
/// <param name="Identity">The version of Identity.</param>
/// <param name="Media">The version of Media.</param>
/// <param name="PostgresMajor">The major version of PostgreSQL.</param>
/// <param name="Folder">The folder of the installation. The configuration is only restored to the same folder.</param>
/// <param name="Dumps">The SHA-256 hashes of the database dumps by service. Empty for a backup of the configuration.</param>
/// <param name="Configuration">Whether it contains the configuration.</param>
public sealed record BackupInfo(string Name, DateTime Created, string? Identity, string? Media, int? PostgresMajor, string Folder, IReadOnlyDictionary<string, string> Dumps, bool Configuration);
