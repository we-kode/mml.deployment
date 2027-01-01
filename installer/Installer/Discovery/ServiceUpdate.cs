namespace Mml.Installer.Discovery;

/// <summary>
/// The newer versions of a service.
/// </summary>
/// <param name="Service">The short name of the service.</param>
/// <param name="Versions">The newest version of every major version, the current one first. Only major versions for the database.</param>
/// <param name="Rebuilt">Whether the used tag has a newer image, e.g. with a new minor version of PostgreSQL.</param>
/// <param name="Checked">Whether the registry was reachable.</param>
public sealed record ServiceUpdate(string Service, IReadOnlyList<string> Versions, bool Rebuilt, bool Checked);
