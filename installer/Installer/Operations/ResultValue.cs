namespace Mml.Installer.Operations;

/// <summary>
/// A value created by an operation.
/// </summary>
/// <param name="Label">The label.</param>
/// <param name="Value">The value.</param>
/// <param name="Download">Whether the value is the name of an exported file.</param>
public sealed record ResultValue(string Label, string Value, bool Download = false);
