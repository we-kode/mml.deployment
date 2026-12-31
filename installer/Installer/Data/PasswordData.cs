namespace Mml.Installer.Data;

/// <summary>
/// The questions about the passwords of the services.
/// </summary>
/// <param name="Selection">The services, whose passwords can be renewed.</param>
/// <param name="Fields">The passwords an admin can enter.</param>
public sealed record PasswordData(IReadOnlyList<Field> Selection, IReadOnlyList<Field> Fields);
