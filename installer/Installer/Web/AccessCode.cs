using System.Security.Cryptography;
using System.Text;

namespace Mml.Installer.Web;

/// <summary>
/// Opens one session with a one-time code, which is only shown in the shell.
/// </summary>
/// <param name="show">Shows a new code.</param>
public sealed class AccessCode(Action<string> show)
{
  private const string Characters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  private const int MaxAttempts = 5;
  private readonly Lock sync = new();
  private string code = string.Empty;
  private string? session;
  private int attempts;

  /// <summary>
  /// Creates and shows a new code.
  /// </summary>
  public void Renew()
  {
    lock (sync)
    {
      code = RandomNumberGenerator.GetString(Characters, 8);
      attempts = 0;
      show($"{code[..4]}-{code[4..]}");
    }
  }

  /// <summary>
  /// Returns a new session for the correct code. It replaces the session before.
  /// </summary>
  public string? Open(string value)
  {
    lock (sync)
    {
      var valid = Same(value.Replace("-", string.Empty).Trim().ToUpperInvariant(), code);
      if (valid)
      {
        session = RandomNumberGenerator.GetHexString(64);
      }

      if (valid || ++attempts >= MaxAttempts)
      {
        Renew();
      }

      return valid ? session : null;
    }
  }

  /// <summary>
  /// Whether the session is valid.
  /// </summary>
  public bool IsValid(string? value)
  {
    lock (sync)
    {
      return session is not null && value is not null && Same(value, session);
    }
  }

  private static bool Same(string left, string right) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
}
