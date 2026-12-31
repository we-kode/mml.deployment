namespace Mml.Installer.Operations;

/// <summary>
/// Something the admin can remove, because the backend does not need it.
/// </summary>
/// <param name="Id">The unique name.</param>
/// <param name="Kind">One of backup, export, data, temporary, log or image.</param>
/// <param name="Name">The shown name.</param>
/// <param name="Bytes">The used storage.</param>
/// <param name="Created">The time it was created or changed.</param>
public sealed record StoredItem(string Id, string Kind, string Name, long Bytes, DateTime Created);
