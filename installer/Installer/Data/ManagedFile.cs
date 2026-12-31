namespace Mml.Installer.Data;

/// <summary>
/// A file of the deployment, which is copied to the server.
/// </summary>
/// <param name="Source">The path in the deployment repository.</param>
/// <param name="Target">The path on the server with placeholders.</param>
/// <param name="Mode">The file mode.</param>
public sealed record ManagedFile(string Source, string Target, string Mode = "644");
