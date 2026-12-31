namespace Mml.Installer.Data;

/// <summary>
/// An option of a field.
/// </summary>
/// <param name="Value">The stored value.</param>
/// <param name="Label">The label.</param>
/// <param name="Help">A short explanation.</param>
public sealed record FieldOption(string Value, LocalizedText Label, LocalizedText? Help = null);
