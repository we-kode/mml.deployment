namespace Mml.Installer.Data;

/// <summary>
/// The settings of an installation.
/// </summary>
/// <param name="Fields">The settings admins can change.</param>
/// <param name="Internal">Variables of the env file, which are set by the tool only.</param>
public sealed record SettingsData(IReadOnlyList<Field> Fields, IReadOnlyList<string> Internal);
