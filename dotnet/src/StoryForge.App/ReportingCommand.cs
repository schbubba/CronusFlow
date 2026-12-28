using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Reporting;

namespace StoryForge.App;

/// <summary>
/// Host-operator Reporting maintenance commands. Snapshot cleanup is global and
/// host-operator only; the host reporting worker also runs bounded automatic
/// cleanup once per 24 hours.
/// </summary>
internal static class ReportingCommand
{
    private const string Usage =
        "Usage: StoryForge.App reporting cleanup-snapshots --data <dir> [--json]";

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error)
    {
        if (args.Length == 0 || args[0] != "cleanup-snapshots")
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        string? dataDirectory = null;
        var json = false;
        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] == "--data"
                && index + 1 < args.Length
                && dataDirectory is null)
            {
                dataDirectory = args[++index];
            }
            else if (args[index] == "--json" && !json)
            {
                json = true;
            }
            else
            {
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }

        try
        {
            var path = Path.Combine(dataDirectory, "reporting.db");
            var expired = 0;
            if (File.Exists(path))
            {
                var store = new ReportingStore(path);
                expired = store
                    .CleanupExpiredSnapshots(DateTimeOffset.UtcNow)
                    .ExpiredSnapshots;
            }

            if (json)
            {
                await output.WriteLineAsync(
                        JsonSerializer.Serialize(new { expiredSnapshots = expired }))
                    .ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync(
                        $"Expired snapshots cleaned: {expired}.")
                    .ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception exception) when (exception is SqliteException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ReportingException)
        {
            await error.WriteLineAsync("Cannot run 'reporting': cleanup failed.")
                .ConfigureAwait(false);
            return 3;
        }
    }
}
