namespace Mml.Installer.Operations;

/// <summary>
/// Something the admin has to know or do.
/// </summary>
public sealed record Note(string Text, string? Docs = null);
