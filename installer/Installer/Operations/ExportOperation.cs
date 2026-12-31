using System.Text;
using Mml.Installer.Discovery;

namespace Mml.Installer.Operations;

/// <summary>
/// Exports the list of the records as CSV.
/// </summary>
public sealed class ExportOperation(DatabaseClient database) : IOperation
{
  private const string Query = "COPY (SELECT record_id, title, date, track_number, duration, a.album_name AS album, ar.name AS artist, g.name AS genre FROM records r LEFT JOIN albums a ON a.album_id = r.album_id LEFT JOIN artists ar ON ar.artist_id = r.artist_id LEFT JOIN genres g ON g.genre_id = r.genre_id ORDER BY date, title) TO STDOUT WITH (FORMAT csv, HEADER, DELIMITER ',')";

  /// <inheritdoc/>
  public string Kind => "export";

  /// <inheritdoc/>
  public Task<OperationPlan> Plan(OperationRequest request, OperationContext context, CancellationToken cancellationToken)
  {
    var installation = context.Installation ?? throw new InstallerException("error.notInstalled");
    return Task.FromResult(new OperationPlan
    {
      Notes = [new Note(context.Text("export.note"), "setup/backend/operations#export-records-to-csv")],
      Steps =
      [
        new PlannedStep("export", context.Text("export.step"), async token =>
        {
          var name = $"records-{DateTime.UtcNow:yyyy-MM-dd-HHmmss}.csv";
          Directory.CreateDirectory(installation.ExportFolder);
          await using var file = File.Create(Path.Combine(installation.ExportFolder, name));
          // Spreadsheets need the mark to recognize UTF-8.
          await file.WriteAsync(Encoding.UTF8.Preamble.ToArray(), token);
          await database.Execute(DatabaseClient.Of(installation, "media").Name, Query, file, token);
          context.Results.Add(new ResultValue(context.Text("export.file"), name, true));
        })
      ]
    });
  }
}
