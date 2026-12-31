using System.Text.Json;
using Mml.Installer.Commands;
using Mml.Installer.Discovery;

namespace Mml.Installer.Test;

public class InstallationFinderTests
{
  [Fact]
  public async Task OneComposeFileIsManageable()
  {
    using var folder = new TestInstallation();
    var found = await Find(folder, ("wekode.mml.identity", folder.Folder), ("wekode.mml.media", folder.Folder));
    Assert.True(found!.Manageable);
    Assert.Equal("project", found.Project);
    Assert.Equal(new Version(4, 0, 2), found.Version);
    Assert.Equal(17, found.PostgresMajor);
  }

  [Fact]
  public async Task SeveralComposeFilesAreNotManageable()
  {
    using var folder = new TestInstallation();
    var found = await Find(folder, ("wekode.mml.identity", "/a"), ("wekode.mml.media", "/b"));
    Assert.False(found!.Manageable);
    Assert.Equal(2, found.Services.Count);
  }

  [Fact]
  public async Task FolderWithoutContainersIsFound()
  {
    using var folder = new TestInstallation();
    Assert.True((await folder.Finder.Find(TestContext.Current.CancellationToken))!.Manageable);
  }

  [Fact]
  public async Task UnreachableDockerIsReported()
  {
    using var folder = new TestInstallation();
    folder.Commands.Answer = _ => new CommandResult(1, string.Empty, "no daemon");
    Assert.Equal("error.docker", (await Assert.ThrowsAsync<InstallerException>(() => folder.Finder.Find())).Key);
  }

  private static Task<Installation?> Find(TestInstallation folder, params (string Name, string Folder)[] containers)
  {
    folder.Commands.Answer = command => command.StartsWith("docker ps") ? new CommandResult(0, string.Join('\n', containers.Select(container => container.Name).Append("wekode.mml.adminer")), string.Empty)
      : command.StartsWith("docker inspect") ? new CommandResult(0, JsonSerializer.Serialize(containers.Select(container => new
      {
        Name = $"/{container.Name}",
        RestartCount = 0,
        State = new { Status = "running" },
        Config = new
        {
          Image = $"w3kod3/{container.Name}:4.0.2",
          Labels = new Dictionary<string, string>
          {
            ["com.docker.compose.project"] = "project",
            ["com.docker.compose.project.working_dir"] = container.Folder,
            ["com.docker.compose.project.config_files"] = Path.Combine(container.Folder, "docker-compose.yml")
          }
        }
      })), string.Empty) : null;
    return folder.Finder.Find();
  }
}
