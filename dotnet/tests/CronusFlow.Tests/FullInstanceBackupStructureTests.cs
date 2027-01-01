using Microsoft.Data.Sqlite;
using CronusFlow.App.Web.Settings;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

namespace CronusFlow.Tests;

public sealed class FullInstanceBackupStructureTests
{
    private const string Passphrase = "structure-backup-test-passphrase-2026";

    [Fact]
    public async Task Full_backup_round_trips_organization_structure_closure_history_and_relationships()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        await SeedStructureDataAsync(data);
        var passphraseFile = WritePassphraseFile(temp.Path);
        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var backup = await service.CreateAsync();
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);

        var restored = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(
            archivePath,
            restored,
            passphraseFile);
        Assert.True(result.FilesRestored > 0);
        var restoredOrganization = Path.Combine(restored, "organization.db");
        Assert.True(File.Exists(restoredOrganization));
        Assert.Equal(
            "4",
            ReadScalar(
                restoredOrganization,
                "SELECT COUNT(*) FROM organization_units WHERE organization_id = 'org_alpha';"));
        Assert.Equal(
            "7",
            ReadScalar(
                restoredOrganization,
                "SELECT COUNT(*) FROM organization_unit_closure WHERE organization_id = 'org_alpha';"));
        Assert.Equal(
            "4",
            ReadScalar(
                restoredOrganization,
                """
                SELECT COUNT(*) FROM organization_unit_closure
                WHERE organization_id = 'org_alpha'
                  AND ancestor_unit_id = descendant_unit_id
                  AND depth = 0;
                """));
        Assert.Equal(
            "Other",
            ReadScalar(
                restoredOrganization,
                """
                SELECT parent.name
                FROM organization_units child
                JOIN organization_units parent
                  ON parent.organization_id = child.organization_id
                 AND parent.unit_id = child.parent_unit_id
                WHERE child.organization_id = 'org_alpha' AND child.name = 'Child';
                """));
        Assert.Equal(
            "2",
            ReadScalar(
                restoredOrganization,
                """
                SELECT COUNT(*) FROM organization_unit_history
                WHERE organization_id = 'org_alpha'
                  AND unit_id = (
                      SELECT unit_id FROM organization_units
                      WHERE organization_id = 'org_alpha' AND name = 'Child');
                """));
        Assert.Equal(
            "org_beta",
            ReadScalar(
                restoredOrganization,
                """
                SELECT target_organization_id FROM organization_relationships
                WHERE source_organization_id = 'org_alpha';
                """));
    }

    [Theory]
    [InlineData(
        "missing-self-closure-row",
        """
        DELETE FROM organization_unit_closure
        WHERE organization_id = 'org_alpha'
          AND ancestor_unit_id = descendant_unit_id
          AND descendant_unit_id = (
              SELECT unit_id FROM organization_units
              WHERE organization_id = 'org_alpha' AND name = 'Grandchild');
        """,
        "closure")]
    [InlineData(
        "wrong-closure-depth",
        """
        UPDATE organization_unit_closure SET depth = 5
        WHERE organization_id = 'org_alpha'
          AND ancestor_unit_id = (
              SELECT unit_id FROM organization_units
              WHERE organization_id = 'org_alpha' AND name = 'Other')
          AND descendant_unit_id = (
              SELECT unit_id FROM organization_units
              WHERE organization_id = 'org_alpha' AND name = 'Grandchild');
        """,
        "closure")]
    [InlineData(
        "missing-ancestor-closure-row",
        """
        DELETE FROM organization_unit_closure
        WHERE organization_id = 'org_alpha'
          AND ancestor_unit_id = (
              SELECT unit_id FROM organization_units
              WHERE organization_id = 'org_alpha' AND name = 'Other')
          AND descendant_unit_id = (
              SELECT unit_id FROM organization_units
              WHERE organization_id = 'org_alpha' AND name = 'Child');
        """,
        "closure")]
    [InlineData(
        "unexpected-closure-row",
        """
        INSERT INTO organization_unit_closure (
            organization_id, ancestor_unit_id, descendant_unit_id, depth)
        VALUES (
            'org_alpha',
            (SELECT unit_id FROM organization_units
             WHERE organization_id = 'org_alpha' AND name = 'Root'),
            (SELECT unit_id FROM organization_units
             WHERE organization_id = 'org_alpha' AND name = 'Other'),
            1);
        """,
        "closure")]
    [InlineData(
        "parent-cycle",
        """
        UPDATE organization_units
        SET parent_unit_id = (
            SELECT unit_id FROM organization_units
            WHERE organization_id = 'org_alpha' AND name = 'Grandchild')
        WHERE organization_id = 'org_alpha' AND name = 'Other';
        """,
        "cycle")]
    public async Task Restore_rejects_tampered_organization_closure_rows(
        string name,
        string tamperSql,
        string expectedMessage)
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, name + "-data");
        await SeedStructureDataAsync(data);
        ExecuteSql(
            Path.Combine(data, OrganizationModuleDatabase.DatabaseFileName),
            tamperSql);
        var passphraseFile = WritePassphraseFile(temp.Path);
        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var backup = await service.CreateAsync();
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var target = Path.Combine(temp.Path, name + "-restored");

        var failure = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(archivePath, target, passphraseFile));
        Assert.Contains(
            expectedMessage,
            failure.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(target));
    }

    private static async Task SeedStructureDataAsync(string data)
    {
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "host-settings.json"), "{}");
        using (var app = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(data, "app.db"),
                       Pooling = false,
                   }.ToString()))
        {
            app.Open();
            using var command = app.CreateCommand();
            command.CommandText = """
                CREATE TABLE organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    description TEXT NULL,
                    owner_user_id TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                INSERT INTO organizations
                    (organization_id, name, description, owner_user_id, status, created_at, updated_at)
                VALUES ('org_alpha', 'Alpha', NULL, 'user_owner', 'active',
                    '2026-12-29T10:00:00Z', '2026-12-29T10:00:00Z');
                INSERT INTO organizations
                    (organization_id, name, description, owner_user_id, status, created_at, updated_at)
                VALUES ('org_beta', 'Beta', NULL, 'user_owner', 'active',
                    '2026-12-29T10:00:00Z', '2026-12-29T10:00:00Z');
                """;
            command.ExecuteNonQuery();
        }

        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, data));
        await coordinator.InitializeAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
        var path = Path.Combine(data, OrganizationModuleDatabase.DatabaseFileName);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");

        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization("org_alpha"));
        var repository = new OrganizationStructureRepository(context);
        var units = new OrganizationUnitService(repository);
        var relationships = new OrganizationRelationshipService(repository);
        var root = await units.CreateAsync(
            new OrganizationUnitCreate(
                "org_alpha",
                null,
                OrganizationUnitTypes.Division,
                "Root",
                "R",
                null,
                new DateOnly(2026, 1, 1),
                "user_owner"),
            CancellationToken.None);
        var child = await units.CreateAsync(
            new OrganizationUnitCreate(
                "org_alpha",
                root.Unit.UnitId,
                OrganizationUnitTypes.Team,
                "Child",
                "C",
                null,
                new DateOnly(2026, 2, 1),
                "user_owner"),
            CancellationToken.None);
        await units.CreateAsync(
            new OrganizationUnitCreate(
                "org_alpha",
                child.Unit.UnitId,
                OrganizationUnitTypes.Team,
                "Grandchild",
                "G",
                null,
                new DateOnly(2026, 2, 2),
                "user_owner"),
            CancellationToken.None);
        var other = await units.CreateAsync(
            new OrganizationUnitCreate(
                "org_alpha",
                null,
                OrganizationUnitTypes.Team,
                "Other",
                "O",
                null,
                new DateOnly(2026, 1, 1),
                "user_owner"),
            CancellationToken.None);
        await units.MoveAsync(
            new OrganizationUnitMove(
                "org_alpha",
                child.Unit.UnitId,
                other.Unit.UnitId,
                new DateOnly(2026, 3, 1),
                "user_owner",
                child.Unit.RowVersion),
            CancellationToken.None);
        await relationships.CreateAsync(
            new OrganizationRelationshipCreate(
                "org_alpha",
                "org_beta",
                OrganizationRelationshipTypes.Partner,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner",
                null),
            CancellationToken.None);
    }

    private static async Task SeedOrganizationAsync(string path, string organizationId)
    {
        var now = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization(organizationId));
        var repository = new OrganizationRepository(context);
        await repository.CreateAsync(
                new OrganizationRecord(
                    organizationId,
                    "Organization " + organizationId,
                    null,
                    null,
                    OrganizationKinds.Company,
                    OrganizationStatuses.Active,
                    null,
                    null,
                    now,
                    now,
                    1),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static void ExecuteSql(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string ReadScalar(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar()) ?? string.Empty;
    }

    private static string WritePassphraseFile(string root)
    {
        var path = Path.Combine(root, "passphrase.txt");
        File.WriteAllText(path, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-structure-backup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
