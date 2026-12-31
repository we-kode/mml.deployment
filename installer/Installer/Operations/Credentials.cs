namespace Mml.Installer.Operations;

/// <summary>
/// The accounts the services use to reach each other.
/// </summary>
public sealed record Credentials
{
  /// <summary>
  /// The root user of the database.
  /// </summary>
  public required Account Root { get; init; }

  /// <summary>
  /// The database users by application.
  /// </summary>
  public required IReadOnlyDictionary<string, Account> Databases { get; init; }

  /// <summary>
  /// The password of the cache.
  /// </summary>
  public required string Cache { get; init; }

  /// <summary>
  /// The users of the message bus by application.
  /// </summary>
  public required IReadOnlyDictionary<string, Account> MessageBus { get; init; }

  /// <summary>
  /// Whether the accounts stored in the database and message bus are the same.
  /// </summary>
  public bool SameAccounts(Credentials other) => Root == other.Root && Same(Databases, other.Databases) && Same(MessageBus, other.MessageBus);

  private static bool Same(IReadOnlyDictionary<string, Account> left, IReadOnlyDictionary<string, Account> right) => left.Count == right.Count && left.All(entry => right.GetValueOrDefault(entry.Key) == entry.Value);
}
