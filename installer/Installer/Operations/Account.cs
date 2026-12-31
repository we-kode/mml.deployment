namespace Mml.Installer.Operations;

/// <summary>
/// The user a service logs in with.
/// </summary>
/// <param name="User">The name.</param>
/// <param name="Password">The password.</param>
public sealed record Account(string User, string Password);
