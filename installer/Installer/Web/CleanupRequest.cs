namespace Mml.Installer.Web;

/// <summary>
/// The entries the admin wants to remove.
/// </summary>
public sealed record CleanupRequest(IReadOnlyList<string>? Ids);
