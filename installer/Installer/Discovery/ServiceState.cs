namespace Mml.Installer.Discovery;

/// <summary>
/// The state of a container.
/// </summary>
/// <param name="Name">The short name of the service.</param>
/// <param name="Image">The image.</param>
/// <param name="State">The state of Docker, e.g. running.</param>
/// <param name="Health">The result of the healthcheck, if there is one.</param>
/// <param name="Restarts">The number of automatic restarts.</param>
/// <param name="Version">The exact version of the program inside of the image, if it is known.</param>
public sealed record ServiceState(string Name, string Image, string State, string? Health, int Restarts, string? Version = null)
{
  /// <summary>
  /// Whether the container runs without known problems.
  /// </summary>
  public bool Ready => State == "running" && Health is null or "healthy";
}
