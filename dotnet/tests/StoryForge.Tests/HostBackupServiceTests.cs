using System.IO.Compression;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Settings;
using StoryForge.App.Web.Workflows;

namespace StoryForge.Tests;

/// <summary>Host backup staging stays private while the archive is written.</summary>
public sealed class HostBackupServiceTests
{
    [Fact]
    public async Task Backup_staging_tree_is_owner_only_while_running()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var data = TemporaryDirectory();
        var projectFile = Path.Combine(data, "projects", "p1", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(projectFile)!);
        File.WriteAllText(projectFile, "private");
        File.WriteAllText(Path.Combine(data, "host-settings.json"), "{}");
        try
        {
            var service = new HostBackupService(data);
            string? observed = null;

            await service.CreateAsync(staging =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                observed = staging;
                Assert.StartsWith(data, staging, StringComparison.Ordinal);
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    new DirectoryInfo(staging).UnixFileMode);
                foreach (var directory in Directory.EnumerateDirectories(
                             staging,
                             "*",
                             SearchOption.AllDirectories))
                {
                    Assert.Equal(
                        UnixFileMode.UserRead
                        | UnixFileMode.UserWrite
                        | UnixFileMode.UserExecute,
                        new DirectoryInfo(directory).UnixFileMode);
                }

                foreach (var file in Directory.EnumerateFiles(
                             staging,
                             "*",
                             SearchOption.AllDirectories))
                {
                    Assert.Equal(
                        UnixFileMode.UserRead | UnixFileMode.UserWrite,
                        File.GetUnixFileMode(file));
                }

                Assert.True(File.Exists(
                    Path.Combine(staging, "projects", "p1", "notes.txt")));
            });

            Assert.NotNull(observed);
            Assert.False(Directory.Exists(observed));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_backup_round_trips_organization_workflows_and_drafts_without_builder_tmp()
    {
        var data = TemporaryDirectory();
        var restored = TemporaryDirectory();
        try
        {
            var installation = Path.Combine(data, "installation");
            Directory.CreateDirectory(installation);
            var builder = new WorkflowBuilderService(installation, data);
            const string organizationId = "org_alpha";
            var draft = builder.CreateDraft(
                organizationId,
                new WorkflowBuilderCreateRequestDto("text-generation"));
            var saved = builder.UpdateDraft(
                organizationId,
                draft.DraftId,
                ToContent(draft) with
                {
                    Id = "org-backup-workflow",
                    Version = "1.0.0",
                    Description = "Backup round trip workflow",
                });
            builder.PublishDraft(organizationId, saved.DraftId);
            var temporaryFile = Path.Combine(
                data,
                "workflow-builder",
                "organizations",
                organizationId,
                "tmp",
                "scratch.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(temporaryFile)!);
            File.WriteAllText(temporaryFile, "temporary builder material");

            var backup = await new HostBackupService(data).CreateAsync();
            var archivePath = Path.Combine(data, "backups", backup.BackupId + ".zip");
            ZipFile.ExtractToDirectory(archivePath, restored);
            Assert.False(Directory.Exists(Path.Combine(
                restored,
                "workflow-builder",
                "organizations",
                organizationId,
                "tmp")));
            var restoredInstallation = Path.Combine(restored, "installation");
            Directory.CreateDirectory(restoredInstallation);
            var restoredBuilder = new WorkflowBuilderService(restoredInstallation, restored);
            Assert.NotNull(restoredBuilder.GetDraft(organizationId, saved.DraftId));
            var restoredCatalog = new WorkflowCatalog(restoredInstallation, restored);
            Assert.NotNull(restoredCatalog.FindPackage(
                organizationId,
                "org-backup-workflow",
                "1.0.0"));
        }
        finally
        {
            Delete(data);
            Delete(restored);
        }
    }

    [Fact]
    public async Task Host_backup_retries_when_operations_database_is_locked()
    {
        var data = TemporaryDirectory();
        try
        {
            var operationsPath = Path.Combine(data, "operations.db");
            using (var setup = Connect(operationsPath))
            {
                using var create = setup.CreateCommand();
                create.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE probe (value TEXT NOT NULL);
                    INSERT INTO probe (value) VALUES ('committed');
                    """;
                create.ExecuteNonQuery();
            }

            Task<HostBackupDto> backupTask;
            using (var writer = Connect(operationsPath))
            {
                using (var lockDatabase = writer.CreateCommand())
                {
                    lockDatabase.CommandText = "PRAGMA locking_mode=EXCLUSIVE;";
                    lockDatabase.ExecuteNonQuery();
                }

                using (var begin = writer.CreateCommand())
                {
                    begin.CommandText = "BEGIN IMMEDIATE";
                    begin.ExecuteNonQuery();
                }

                using (var insert = writer.CreateCommand())
                {
                    insert.CommandText = "INSERT INTO probe (value) VALUES ('pending');";
                    insert.ExecuteNonQuery();
                }

                backupTask = new HostBackupService(data).CreateAsync();
                await Task.Delay(TimeSpan.FromMilliseconds(200));
                using var commit = writer.CreateCommand();
                commit.CommandText = "COMMIT";
                commit.ExecuteNonQuery();
            }

            var backup = await backupTask;
            var archivePath = Path.Combine(data, "backups", backup.BackupId + ".zip");
            using var archive = ZipFile.OpenRead(archivePath);
            var entry = Assert.Single(
                archive.Entries,
                item => item.FullName == "operations.db");
            var restored = Path.Combine(data, "restored-operations.db");
            entry.ExtractToFile(restored);
            using var restoredConnection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = restored,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            restoredConnection.Open();
            using var query = restoredConnection.CreateCommand();
            query.CommandText = "SELECT value FROM probe ORDER BY value;";
            using var reader = query.ExecuteReader();
            var values = new List<string>();
            while (reader.Read())
            {
                values.Add(reader.GetString(0));
            }

            Assert.Equal(["committed", "pending"], values);
        }
        finally
        {
            Delete(data);
        }
    }

    private static SqliteConnection Connect(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
        connection.Open();
        return connection;
    }

    private static WorkflowBuilderDraftContentDto ToContent(WorkflowBuilderDraftDto draft) =>
        new(
            draft.Schema,
            draft.Id,
            draft.Name,
            draft.Version,
            draft.Description,
            draft.Category,
            draft.Subcategory,
            draft.Metadata,
            draft.RequiredCapabilities,
            draft.Inputs,
            draft.Outputs,
            draft.Models,
            draft.Steps);

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-backup-service-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
