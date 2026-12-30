using Microsoft.Data.Sqlite;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationStructureServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static string DbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, OrganizationModuleDatabase.DatabaseFileName);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.MigrateAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static async Task SeedOrganizationAsync(string path, string organizationId)
    {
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
                    Now,
                    Now,
                    1),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static async Task<OrganizationUnitChangeResult> CreateUnitAsync(
        OrganizationModuleDatabaseContext context,
        string name,
        string? parentUnitId,
        DateOnly effectiveFrom,
        string unitType = OrganizationUnitTypes.Department,
        string? code = null)
    {
        return await context.Units
            .CreateAsync(
                new OrganizationUnitCreate(
                    context.OrganizationId,
                    parentUnitId,
                    unitType,
                    name,
                    code,
                    null,
                    effectiveFrom,
                    "user_owner"),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private sealed class OrganizationModuleDatabaseContext : IDisposable
    {
        public OrganizationModuleDatabaseContext(
            string path,
            string organizationId,
            IOrganizationUnitArchivePreCheck? preCheck = null)
        {
            OrganizationId = organizationId;
            Db = OrganizationModuleDatabase.CreateDbContext(path);
            Db.UseScope(DataScope.ForOrganization(organizationId));
            Repository = new OrganizationStructureRepository(Db);
            Units = new OrganizationUnitService(Repository, preCheck);
            Relationships = new OrganizationRelationshipService(Repository);
        }

        public string OrganizationId { get; }

        public OrganizationDbContext Db { get; }

        public OrganizationStructureRepository Repository { get; }

        public OrganizationUnitService Units { get; }

        public OrganizationRelationshipService Relationships { get; }

        public void Dispose() => Db.Dispose();
    }

    private sealed class BlockedArchivePreCheck : IOrganizationUnitArchivePreCheck
    {
        public Task<OrganizationUnitArchivePreCheckResult> CheckAsync(
            string organizationId,
            string unitId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                OrganizationUnitArchivePreCheckResult.Blocked(
                    "The unit still has open positions.",
                    openPositionCount: 2));
    }

    [Fact]
    public async Task Migration_and_schema_constraints_cover_units_closure_history_and_archive_state()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-schema");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
        connection.Open();

        void InsertUnit(
            string unitId,
            string organizationId,
            string? parentUnitId,
            string name,
            string? code = null,
            string status = "active",
            string effectiveFrom = "2026-01-01",
            string? effectiveTo = null)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO organization_units (
                    unit_id, organization_id, parent_unit_id, unit_type, name,
                    name_normalized, code, status, effective_from, effective_to,
                    created_at, updated_at, row_version)
                VALUES (
                    $unit, $org, $parent, 'department', $name, $nameNormalized,
                    $code, $status, $from, $to, $created, $created, 1);
                """;
            command.Parameters.AddWithValue("$unit", unitId);
            command.Parameters.AddWithValue("$org", organizationId);
            command.Parameters.AddWithValue("$parent", (object?)parentUnitId ?? DBNull.Value);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$nameNormalized", name.Trim().ToLowerInvariant());
            command.Parameters.AddWithValue("$code", (object?)code ?? DBNull.Value);
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$from", effectiveFrom);
            command.Parameters.AddWithValue("$to", (object?)effectiveTo ?? DBNull.Value);
            command.Parameters.AddWithValue(
                "$created",
                "2026-12-29T10:00:00.0000000+00:00");
            command.ExecuteNonQuery();
        }

        InsertUnit("unit_beta_root", "org_beta", null, "Beta root");
        Assert.Throws<SqliteException>(() =>
            InsertUnit("unit_cross", "org_alpha", "unit_beta_root", "Cross parent"));
        Assert.Throws<SqliteException>(() =>
            InsertUnit("unit_self", "org_alpha", "unit_self", "Self parent"));
        InsertUnit("unit_parent", "org_alpha", null, "Parent", "P1");
        InsertUnit("unit_child_a", "org_alpha", "unit_parent", "Child", "C1");
        Assert.Throws<SqliteException>(() =>
            InsertUnit("unit_child_dup_name", "org_alpha", "unit_parent", " child ", "C2"));
        Assert.Throws<SqliteException>(() =>
            InsertUnit("unit_child_dup_code", "org_alpha", "unit_parent", "Other", "C1"));
        Assert.Throws<SqliteException>(() =>
            InsertUnit("unit_dup_root", "org_alpha", null, " parent "));
        // Archived rows are outside the active partial unique indexes.
        InsertUnit(
            "unit_archived_a", "org_alpha", null, "Archived",
            status: "archived", effectiveFrom: "2026-01-01", effectiveTo: "2026-02-01");
        InsertUnit(
            "unit_archived_b", "org_alpha", null, "Archived",
            code: "C1", status: "archived", effectiveFrom: "2026-01-01",
            effectiveTo: "2026-02-01");
        Assert.Throws<SqliteException>(() =>
            InsertUnit(
                "unit_bad_dates", "org_alpha", null, "Bad dates",
                effectiveFrom: "2026-02-01", effectiveTo: "2026-02-01"));

        using (var closure = connection.CreateCommand())
        {
            closure.CommandText = """
                INSERT INTO organization_unit_closure (
                    organization_id, ancestor_unit_id, descendant_unit_id, depth)
                VALUES ('org_alpha', 'unit_parent', 'unit_parent', 0);
                """;
            closure.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() =>
        {
            using var bad = connection.CreateCommand();
            bad.CommandText = """
                INSERT INTO organization_unit_closure (
                    organization_id, ancestor_unit_id, descendant_unit_id, depth)
                VALUES ('org_alpha', 'unit_parent', 'unit_parent', 1);
                """;
            bad.ExecuteNonQuery();
        });
        Assert.Throws<SqliteException>(() =>
        {
            using var bad = connection.CreateCommand();
            bad.CommandText = """
                INSERT INTO organization_unit_closure (
                    organization_id, ancestor_unit_id, descendant_unit_id, depth)
                VALUES ('org_alpha', 'unit_parent', 'unit_child_a', 20);
                """;
            bad.ExecuteNonQuery();
        });

        using (var indexes = connection.CreateCommand())
        {
            indexes.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'index' AND name IN (
                    'organization_units_active_sibling_name',
                    'organization_units_active_code',
                    'organization_unit_closure_descendant',
                    'organization_unit_history_open',
                    'organization_relationships_active_unique');
                """;
            Assert.Equal(5L, Convert.ToInt64(indexes.ExecuteScalar()));
        }

        using (var tables = connection.CreateCommand())
        {
            tables.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table' AND name IN (
                    'organization_units',
                    'organization_unit_closure',
                    'organization_unit_history',
                    'organization_relationships');
                """;
            Assert.Equal(4L, Convert.ToInt64(tables.ExecuteScalar()));
        }

        using (var triggers = connection.CreateCommand())
        {
            triggers.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'trigger' AND name IN (
                    'organization_unit_history_no_delete',
                    'organization_unit_history_close_only');
                """;
            Assert.Equal(2L, Convert.ToInt64(triggers.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task Unit_lifecycle_closure_history_queries_conflicts_and_depth_are_enforced()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-units");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");

        string rootId;
        string departmentId;
        string teamId;
        using (var context = new OrganizationModuleDatabaseContext(path, "org_alpha"))
        {
            var root = await CreateUnitAsync(
                context,
                "Operations",
                null,
                new DateOnly(2026, 1, 1),
                OrganizationUnitTypes.Division,
                "OPS");
            rootId = root.Unit.UnitId;
            Assert.Equal(OrganizationStructureEventTypes.UnitCreated, root.Event.EventType);
            var department = await CreateUnitAsync(
                context,
                "Support",
                rootId,
                new DateOnly(2026, 2, 1),
                OrganizationUnitTypes.Department,
                "SUP");
            departmentId = department.Unit.UnitId;
            var team = await CreateUnitAsync(
                context,
                "Tier 1",
                departmentId,
                new DateOnly(2026, 3, 1),
                OrganizationUnitTypes.Team,
                "T1");
            teamId = team.Unit.UnitId;

            var children = await context.Repository.GetSubtreeAsync(
                "org_alpha", rootId, includeArchived: true, CancellationToken.None);
            Assert.Equal(
                [rootId, departmentId, teamId],
                children.Select(item => item.UnitId).ToArray());
            Assert.Equal(3, children.Count);
            var ancestors = await context.Repository.GetAncestorsAsync(
                "org_alpha", teamId, includeSelf: false, CancellationToken.None);
            Assert.Equal(
                [rootId, departmentId],
                ancestors.Select(item => item.UnitId).ToArray());
            var tree = await context.Units.GetTreeAsync(
                "org_alpha", includeArchived: false, asOf: null, CancellationToken.None);
            var treeRoot = Assert.Single(tree);
            Assert.Equal(rootId, treeRoot.Unit.UnitId);
            Assert.Equal(departmentId, Assert.Single(treeRoot.Children).Unit.UnitId);
            Assert.Equal(
                teamId,
                Assert.Single(Assert.Single(treeRoot.Children).Children).Unit.UnitId);

            // Duplicate active sibling names/codes conflict; another parent allows the name.
            var duplicate = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                CreateUnitAsync(
                    context, " support ", rootId, new DateOnly(2026, 2, 2)));
            Assert.Equal(OrganizationStructureErrorCodes.UnitAlreadyExists, duplicate.Code);
            var duplicateCode = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                CreateUnitAsync(
                    context, "Other", rootId, new DateOnly(2026, 2, 2), code: "SUP"));
            Assert.Equal(OrganizationStructureErrorCodes.UnitAlreadyExists, duplicateCode.Code);
            var otherRoot = await CreateUnitAsync(
                context, "Support", null, new DateOnly(2026, 2, 2),
                code: "SUP2");
            Assert.Equal("Support", otherRoot.Unit.Name);

            // Rename uses effective-dated history and rejects stale row versions.
            using var renamedContext = new OrganizationModuleDatabaseContext(
                path, "org_alpha");
            var renamed = await renamedContext.Units.UpdateAsync(
                new OrganizationUnitUpdate(
                    "org_alpha",
                    teamId,
                    OrganizationUnitTypes.Team,
                    "Tier One",
                    "T1",
                    "First-line support",
                    new DateOnly(2026, 4, 1),
                    "user_owner",
                    ExpectedRowVersion: 1,
                    "Rename team"),
                CancellationToken.None);
            Assert.Equal("Tier One", renamed.Unit.Name);
            Assert.Equal(2, renamed.Unit.RowVersion);
            Assert.Equal(OrganizationStructureEventTypes.UnitRenamed, renamed.Event.EventType);
            Assert.Equal(new DateOnly(2026, 4, 1), renamed.Event.EffectiveFrom);
            Assert.Equal("T1", renamed.Event.Code);
            Assert.Equal("Rename team", renamed.Event.ChangeReason);
            var stale = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                renamedContext.Units.UpdateAsync(
                    new OrganizationUnitUpdate(
                        "org_alpha",
                        teamId,
                        OrganizationUnitTypes.Team,
                        "Stale",
                        "T1",
                        null,
                        new DateOnly(2026, 4, 2),
                        "user_owner",
                        1),
                    CancellationToken.None));
            Assert.Equal(OrganizationErrorCodes.RowVersionConflict, stale.Code);

            // History reconstructs previous parent and names for any date.
            using var historyContext = new OrganizationModuleDatabaseContext(
                path, "org_alpha");
            var beforeRename = await historyContext.Units.GetAtDateAsync(
                "org_alpha", teamId, new DateOnly(2026, 3, 15), CancellationToken.None);
            Assert.NotNull(beforeRename);
            Assert.Equal("Tier 1", beforeRename!.Name);
            Assert.Equal(departmentId, beforeRename.ParentUnitId);
            Assert.Equal(new DateOnly(2026, 3, 1), beforeRename.EffectiveFrom);
            Assert.Null(beforeRename.EffectiveTo);
            var afterRename = await historyContext.Units.GetAtDateAsync(
                "org_alpha", teamId, new DateOnly(2026, 4, 15), CancellationToken.None);
            Assert.Equal("Tier One", afterRename!.Name);
            Assert.Equal(departmentId, afterRename.ParentUnitId);
            Assert.Equal(new DateOnly(2026, 3, 1), afterRename.EffectiveFrom);
            Assert.Null(afterRename.EffectiveTo);

            // Cycle guard, then a legal move updates closure and history atomically.
            var cycle = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                historyContext.Units.MoveAsync(
                    new OrganizationUnitMove(
                        "org_alpha",
                        departmentId,
                        teamId,
                        new DateOnly(2026, 5, 1),
                        "user_owner",
                        1),
                    CancellationToken.None));
            Assert.Equal(OrganizationStructureErrorCodes.UnitCycle, cycle.Code);

            var moved = await historyContext.Units.MoveAsync(
                new OrganizationUnitMove(
                    "org_alpha",
                    teamId,
                    rootId,
                    new DateOnly(2026, 5, 1),
                    "user_owner",
                    2),
                CancellationToken.None);
            Assert.Equal(rootId, moved.Unit.ParentUnitId);
            Assert.Equal(3, moved.Unit.RowVersion);
            Assert.Equal(OrganizationStructureEventTypes.UnitMoved, moved.Event.EventType);
            Assert.Equal(new DateOnly(2026, 5, 1), moved.Event.EffectiveFrom);
            Assert.Equal("T1", moved.Event.Code);

            using var afterMove = new OrganizationModuleDatabaseContext(
                path, "org_alpha");
            var rootClosure = await afterMove.Repository.GetSubtreeAsync(
                "org_alpha", rootId, includeArchived: true, CancellationToken.None);
            Assert.Equal(rootId, rootClosure[0].UnitId);
            Assert.Equal(
                new[] { rootId, departmentId, teamId }.Order(StringComparer.Ordinal),
                rootClosure.Select(item => item.UnitId).Order(StringComparer.Ordinal));
            var departmentClosure = await afterMove.Repository.GetSubtreeAsync(
                "org_alpha", departmentId, includeArchived: true, CancellationToken.None);
            Assert.Equal([departmentId], departmentClosure.Select(item => item.UnitId).ToArray());
            var movedHistory = await afterMove.Units.GetAtDateAsync(
                "org_alpha", teamId, new DateOnly(2026, 5, 15), CancellationToken.None);
            Assert.Equal(rootId, movedHistory!.ParentUnitId);
            Assert.Equal("Tier One", movedHistory.Name);
            Assert.Equal(new DateOnly(2026, 3, 1), movedHistory.EffectiveFrom);
            Assert.Null(movedHistory.EffectiveTo);
            var beforeMove = await afterMove.Units.GetAtDateAsync(
                "org_alpha", teamId, new DateOnly(2026, 4, 15), CancellationToken.None);
            Assert.Equal(departmentId, beforeMove!.ParentUnitId);

            // Concurrent move with a stale version returns 409 and leaves closure intact.
            var secondContext = new OrganizationModuleDatabaseContext(path, "org_alpha");
            var concurrent = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                secondContext.Units.MoveAsync(
                    new OrganizationUnitMove(
                        "org_alpha",
                        teamId,
                        departmentId,
                        new DateOnly(2026, 5, 2),
                        "user_owner",
                        2),
                    CancellationToken.None));
            Assert.Equal(OrganizationErrorCodes.RowVersionConflict, concurrent.Code);
            var afterConflict = await afterMove.Repository.GetAncestorsAsync(
                "org_alpha", teamId, includeSelf: false, CancellationToken.None);
            Assert.Equal([rootId], afterConflict.Select(item => item.UnitId).ToArray());

            // Archive is blocked while active children exist.
            var blockedParent = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                afterMove.Units.ArchiveAsync(
                    new OrganizationUnitArchive(
                        "org_alpha",
                        rootId,
                        new DateOnly(2026, 6, 1),
                        "user_owner",
                        1),
                    CancellationToken.None));
            Assert.Equal(OrganizationStructureErrorCodes.UnitHasChildren, blockedParent.Code);

            // Archive requires a date later than effectiveFrom and retains closure rows.
            var archived = await afterMove.Units.ArchiveAsync(
                new OrganizationUnitArchive(
                    "org_alpha",
                    teamId,
                    new DateOnly(2026, 6, 1),
                    "user_owner",
                    3,
                    "Team closed"),
                CancellationToken.None);
            Assert.Equal(OrganizationUnitStatuses.Archived, archived.Unit.Status);
            Assert.Equal(new DateOnly(2026, 6, 1), archived.Unit.EffectiveTo);
            Assert.Equal(OrganizationStructureEventTypes.UnitArchived, archived.Event.EventType);
            var inactive = await afterMove.Units.ListAsync(
                "org_alpha", includeArchived: false, CancellationToken.None);
            Assert.DoesNotContain(inactive, item => item.UnitId == teamId);
            var all = await afterMove.Units.ListAsync(
                "org_alpha", includeArchived: true, CancellationToken.None);
            Assert.Contains(all, item => item.UnitId == teamId);
            var archivedSubtree = await afterMove.Repository.GetSubtreeAsync(
                "org_alpha", rootId, includeArchived: true, CancellationToken.None);
            Assert.Contains(archivedSubtree, item => item.UnitId == teamId);
            var history = await afterMove.Units.GetHistoryAsync(
                "org_alpha", teamId, CancellationToken.None);
            Assert.Equal(4, history.Count);
            Assert.Null(history[^1].ValidTo);
            Assert.Equal("Team closed", history[^1].ChangeReason);
            Assert.Equal(new DateOnly(2026, 6, 1), history[^2].ValidTo);
            Assert.Equal(rootId, history[^2].ParentUnitId);
            Assert.Equal(new DateOnly(2026, 5, 1), history[1].ValidTo);
            Assert.Equal(departmentId, history[1].ParentUnitId);
            Assert.Equal(new DateOnly(2026, 4, 1), history[0].ValidTo);
            Assert.Equal("Tier 1", history[0].Name);
            var archivedSnapshot = await afterMove.Units.GetAtDateAsync(
                "org_alpha", teamId, new DateOnly(2026, 6, 15), CancellationToken.None);
            Assert.Equal(OrganizationUnitStatuses.Archived, archivedSnapshot!.Status);
            Assert.Equal(new DateOnly(2026, 3, 1), archivedSnapshot.EffectiveFrom);
            Assert.Equal(new DateOnly(2026, 6, 1), archivedSnapshot.EffectiveTo);

            // History rows are append-only; only closing an open row is allowed.
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Pooling = false,
                }.ToString());
            connection.Open();
            using (var delete = connection.CreateCommand())
            {
                delete.CommandText =
                    "DELETE FROM organization_unit_history WHERE history_id = $id;";
                delete.Parameters.AddWithValue("$id", history[0].HistoryId);
                Assert.Throws<SqliteException>(() => delete.ExecuteNonQuery());
            }
            using (var rewrite = connection.CreateCommand())
            {
                rewrite.CommandText =
                    "UPDATE organization_unit_history SET name = 'Tampered' WHERE history_id = $id;";
                rewrite.Parameters.AddWithValue("$id", history[^1].HistoryId);
                Assert.Throws<SqliteException>(() => rewrite.ExecuteNonQuery());
            }
            using (var reopen = connection.CreateCommand())
            {
                reopen.CommandText =
                    "UPDATE organization_unit_history SET valid_to = NULL WHERE history_id = $id;";
                reopen.Parameters.AddWithValue("$id", history[0].HistoryId);
                Assert.Throws<SqliteException>(() => reopen.ExecuteNonQuery());
            }
        }

        // A pre-check port blocks archival with a conflict and keeps the unit active.
        using (var blockedRootContext = new OrganizationModuleDatabaseContext(
                   path,
                   "org_alpha",
                   new BlockedArchivePreCheck()))
        {
            var blocked = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                blockedRootContext.Units.ArchiveAsync(
                    new OrganizationUnitArchive(
                        "org_alpha",
                        departmentId,
                        new DateOnly(2026, 6, 1),
                        "user_owner",
                        1),
                    CancellationToken.None));
            Assert.Equal(
                OrganizationStructureErrorCodes.UnitHasOpenPositions,
                blocked.Code);
            var stillActive = await blockedRootContext.Units.GetAsync(
                "org_alpha", departmentId, CancellationToken.None);
            Assert.Equal(OrganizationUnitStatuses.Active, stillActive!.Status);
        }

        // Depth limit is 20 levels per path (19 edges).
        string lastRoot = string.Empty;
        using (var depthContext = new OrganizationModuleDatabaseContext(path, "org_alpha"))
        {
            var chainRoot = await CreateUnitAsync(
                depthContext,
                "Depth root",
                null,
                new DateOnly(2026, 1, 1),
                OrganizationUnitTypes.Division);
            lastRoot = chainRoot.Unit.UnitId;
            for (var level = 2; level <= 20; level++)
            {
                var next = await CreateUnitAsync(
                    depthContext,
                    "Depth level " + level,
                    lastRoot,
                    new DateOnly(2026, 1, 1));
                lastRoot = next.Unit.UnitId;
            }

            var tooDeep = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                CreateUnitAsync(
                    depthContext,
                    "Depth level 21",
                    lastRoot,
                    new DateOnly(2026, 1, 1)));
            Assert.Equal(OrganizationStructureErrorCodes.UnitDepthExceeded, tooDeep.Code);
        }

        // Purge removes structure rows before organizations.
        using (var purgeContext = new OrganizationModuleDatabaseContext(path, "org_alpha"))
        {
            var relationship = await purgeContext.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_alpha",
                    "org_beta",
                    "partner",
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner",
                    null),
                CancellationToken.None);
            Assert.Equal(OrganizationRelationshipStatuses.Active, relationship.Relationship.Status);
        }

        Assert.Equal(2, await OrganizationModuleDatabase.PurgeAllDataAsync(path, CancellationToken.None));
        Assert.Equal(0L, CountRows(path, "organizations"));
        Assert.Equal(0L, CountRows(path, "organization_units"));
        Assert.Equal(0L, CountRows(path, "organization_unit_closure"));
        Assert.Equal(0L, CountRows(path, "organization_unit_history"));
        Assert.Equal(0L, CountRows(path, "organization_relationships"));
    }

    [Fact]
    public async Task Migration_from_version_two_applies_and_backup_restores_previous_schema()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-migration");
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, database.DataDirectory));
        var first = await coordinator.MigrateAsync(
            [OrganizationModuleDatabase.CreateDescriptor()],
            CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, first[0].Kind);
        var path = DbPath(database.DataDirectory);
        ExecuteDatabaseSql(
            path,
            """
            DROP TABLE template_instantiations;
            DROP TABLE template_update_proposals;
            DROP TABLE organization_template_adoptions;
            DROP TABLE template_unit_responsibilities;
            DROP TABLE template_position_responsibilities;
            DROP TABLE template_role_responsibilities;
            DROP TABLE template_role_authorities;
            DROP TABLE template_workforce_requirements;
            DROP TABLE template_policy_associations;
            DROP TABLE template_workflow_associations;
            DROP TABLE template_schedule_expectations;
            DROP TABLE template_job_definition_duties;
            DROP TABLE template_position_definitions;
            DROP TABLE template_role_definitions;
            DROP TABLE template_responsibility_definitions;
            DROP TABLE template_job_definitions;
            DROP TABLE template_unit_definitions;
            DROP TABLE organization_template_versions;
            DROP TABLE organization_templates;
            DROP TABLE responsibility_assignments;
            DROP TABLE organizational_role_assignments;
            DROP TABLE organizational_role_responsibilities;
            DROP TABLE organizational_role_authorities;
            DROP TABLE responsibility_definitions;
            DROP TABLE organizational_roles;
            DROP TABLE approval_authorities;
            DROP TABLE organization_relationships;
            DROP TABLE organization_unit_history;
            DROP TABLE organization_unit_closure;
            DROP TABLE organization_units;
            DELETE FROM __EFMigrationsHistory
            WHERE MigrationId IN (
                '20261229000003_OrganizationStructure',
                '20261230000002_OrganizationGovernance',
                '20261230000003_OrganizationTemplates',
                '20261230000004_OrganizationGovernanceTemplateProvenance');
            """);

        var upgraded = await coordinator.MigrateAsync(
            [OrganizationModuleDatabase.CreateDescriptor()],
            CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Upgraded, upgraded[0].Kind);
        Assert.NotNull(upgraded[0].BackupPath);
        Assert.True(File.Exists(upgraded[0].BackupPath));
        Assert.Equal(
            4L,
            CountTables(path, "organization_units", "organization_unit_closure",
                "organization_unit_history", "organization_relationships"));

        // Repository rollback convention: restore the pre-upgrade backup, which
        // contains the version-two schema without the structure tables.
        Assert.Equal(
            0L,
            CountTables(upgraded[0].BackupPath!,
                "organization_units", "organization_unit_closure",
                "organization_unit_history", "organization_relationships"));
        using (var backup = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = upgraded[0].BackupPath,
                       Pooling = false,
                   }.ToString()))
        {
            backup.Open();
            using var history = backup.CreateCommand();
            history.CommandText =
                "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId IN ('20261229000001_OrganizationFoundation', '20261229000002_OrganizationSyncOutbox');";
            Assert.Equal(2L, Convert.ToInt64(history.ExecuteScalar()));
            using var restoredCount = backup.CreateCommand();
            restoredCount.CommandText =
                "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId = '20261229000003_OrganizationStructure';";
            Assert.Equal(0L, Convert.ToInt64(restoredCount.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task Unit_update_without_name_change_emits_updated_event_and_rename_emits_renamed()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-update-event");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        using var context = new OrganizationModuleDatabaseContext(path, "org_alpha");
        var created = await CreateUnitAsync(
            context,
            "Finance",
            null,
            new DateOnly(2026, 1, 1),
            OrganizationUnitTypes.Department,
            "FIN");
        var updated = await context.Units.UpdateAsync(
            new OrganizationUnitUpdate(
                "org_alpha",
                created.Unit.UnitId,
                OrganizationUnitTypes.Department,
                "Finance",
                "FIN",
                "Updated description",
                new DateOnly(2026, 2, 1),
                "user_owner",
                1),
            CancellationToken.None);
        Assert.Equal(OrganizationStructureEventTypes.UnitUpdated, updated.Event.EventType);
        Assert.Equal("update", updated.Event.Action);
        Assert.Equal("user_owner", updated.Event.ChangedByPrincipalId);
        Assert.Equal(new DateOnly(2026, 2, 1), updated.Event.EffectiveFrom);
        Assert.Equal("FIN", updated.Event.Code);
        var renamed = await context.Units.UpdateAsync(
            new OrganizationUnitUpdate(
                "org_alpha",
                created.Unit.UnitId,
                OrganizationUnitTypes.Department,
                "Group Finance",
                "FIN",
                "Updated description",
                new DateOnly(2026, 3, 1),
                "user_owner",
                2),
            CancellationToken.None);
        Assert.Equal(OrganizationStructureEventTypes.UnitRenamed, renamed.Event.EventType);
        Assert.Equal("rename", renamed.Event.Action);
        var history = await context.Units.GetHistoryAsync(
            "org_alpha", created.Unit.UnitId, CancellationToken.None);
        Assert.Equal(3, history.Count);
    }

    [Fact]
    public async Task Tenant_scope_fails_closed_for_units_and_relationships()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-scope");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");

        string alphaRoot;
        using (var alpha = new OrganizationModuleDatabaseContext(path, "org_alpha"))
        {
            alphaRoot = (await CreateUnitAsync(
                alpha, "Alpha root", null, new DateOnly(2026, 1, 1))).Unit.UnitId;
            await alpha.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_alpha",
                    "org_beta",
                    "partner",
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner",
                    null),
                CancellationToken.None);
        }

        using var alphaContext = OrganizationModuleDatabase.CreateDbContext(path);
        alphaContext.UseScope(DataScope.ForOrganization("org_alpha"));
        var alphaRepo = new OrganizationStructureRepository(alphaContext);
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.ListUnitsAsync("org_beta", true, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetUnitAsync("org_beta", alphaRoot, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.ListRelationshipsAsync("org_beta", CancellationToken.None));

        using var unscoped = OrganizationModuleDatabase.CreateDbContext(path);
        var unscopedRepo = new OrganizationStructureRepository(unscoped);
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.GetUnitAsync("org_alpha", alphaRoot, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.CreateUnitAsync(
                new OrganizationUnitCreate(
                    "org_alpha", null, "team", "No scope", null, null,
                    new DateOnly(2026, 1, 1), "user_owner"),
                Now,
                CancellationToken.None));

        using var beta = new OrganizationModuleDatabaseContext(path, "org_beta");
        Assert.Empty(await beta.Units.ListAsync("org_beta", true, CancellationToken.None));
        Assert.Empty(await beta.Relationships.ListAsync("org_beta", CancellationToken.None));
        var betaRepo = new OrganizationStructureRepository(beta.Db);
        await Assert.ThrowsAsync<DataScopeException>(() =>
            betaRepo.GetUnitAsync("org_alpha", alphaRoot, CancellationToken.None));
    }

    [Fact]
    public async Task Relationships_validate_duplicates_dates_end_state_and_visibility()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-relationships");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");
        await SeedOrganizationAsync(path, "org_gamma");

        using var alpha = new OrganizationModuleDatabaseContext(path, "org_alpha");
        var created = await alpha.Relationships.CreateAsync(
            new OrganizationRelationshipCreate(
                "org_alpha",
                "org_beta",
                OrganizationRelationshipTypes.Partner,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner",
                "Channel partner"),
            CancellationToken.None);
        Assert.Equal(OrganizationStructureEventTypes.RelationshipAdded, created.Event.EventType);
        Assert.Equal("user_owner", created.Event.ChangedByPrincipalId);
        Assert.Equal("org_alpha", created.Relationship.SourceOrganizationId);
        Assert.Equal("org_beta", created.Relationship.TargetOrganizationId);

        var self = await Assert.ThrowsAsync<OrganizationValidationException>(() =>
            alpha.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_alpha",
                    "org_alpha",
                    OrganizationRelationshipTypes.Partner,
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner",
                    null),
                CancellationToken.None));
        Assert.Equal(400, self.StatusCode);
        Assert.Equal(OrganizationStructureErrorCodes.RelationshipSelf, self.Code);

        var duplicate = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
            alpha.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_alpha",
                    "org_beta",
                    OrganizationRelationshipTypes.Partner,
                    new DateOnly(2026, 2, 1),
                    null,
                    "user_owner",
                    null),
                CancellationToken.None));
        Assert.Equal(
            OrganizationStructureErrorCodes.RelationshipAlreadyExists,
            duplicate.Code);
        Assert.Equal(409, duplicate.StatusCode);

        var differentType = await alpha.Relationships.CreateAsync(
            new OrganizationRelationshipCreate(
                "org_alpha",
                "org_beta",
                OrganizationRelationshipTypes.Supplier,
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 12, 31),
                "user_owner",
                null),
            CancellationToken.None);
        Assert.Equal("supplier", differentType.Relationship.RelationshipType);

        var badDates = await Assert.ThrowsAsync<OrganizationValidationException>(() =>
            alpha.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_alpha",
                    "org_gamma",
                    OrganizationRelationshipTypes.Customer,
                    new DateOnly(2026, 3, 1),
                    new DateOnly(2026, 3, 1),
                    "user_owner",
                    null),
                CancellationToken.None));
        Assert.Equal(OrganizationStructureErrorCodes.RelationshipEffectiveDate, badDates.Code);

        var missingTarget = await Assert.ThrowsAsync<OrganizationNotFoundException>(() =>
            alpha.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_alpha",
                    "org_missing",
                    OrganizationRelationshipTypes.Customer,
                    new DateOnly(2026, 3, 1),
                    null,
                    "user_owner",
                    null),
                CancellationToken.None));
        Assert.Equal(
            OrganizationStructureErrorCodes.RelationshipTargetNotFound,
            missingTarget.Code);

        var stale = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
            alpha.Relationships.EndAsync(
                new OrganizationRelationshipEnd(
                    "org_alpha",
                    created.Relationship.RelationshipId,
                    new DateOnly(2026, 6, 1),
                    5,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(OrganizationErrorCodes.RowVersionConflict, stale.Code);

        var ended = await alpha.Relationships.EndAsync(
            new OrganizationRelationshipEnd(
                "org_alpha",
                created.Relationship.RelationshipId,
                new DateOnly(2026, 6, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationRelationshipStatuses.Ended, ended.Relationship.Status);
        Assert.Equal(new DateOnly(2026, 6, 1), ended.Relationship.EffectiveTo);
        Assert.Equal(OrganizationStructureEventTypes.RelationshipEnded, ended.Event.EventType);
        Assert.Equal("user_owner", ended.Event.ChangedByPrincipalId);
        var endAgain = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
            alpha.Relationships.EndAsync(
                new OrganizationRelationshipEnd(
                    "org_alpha",
                    created.Relationship.RelationshipId,
                    new DateOnly(2026, 7, 1),
                    2,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(OrganizationStructureErrorCodes.RelationshipEnded, endAgain.Code);

        // After ending, the same active pair/type can be recorded again.
        var recreated = await alpha.Relationships.CreateAsync(
            new OrganizationRelationshipCreate(
                "org_alpha",
                "org_beta",
                OrganizationRelationshipTypes.Partner,
                new DateOnly(2026, 7, 1),
                null,
                "user_owner",
                null),
            CancellationToken.None);
        Assert.Equal(OrganizationRelationshipStatuses.Active, recreated.Relationship.Status);

        var beforeInvalidEnd = await Assert.ThrowsAsync<OrganizationValidationException>(() =>
            alpha.Relationships.EndAsync(
                new OrganizationRelationshipEnd(
                    "org_alpha",
                    recreated.Relationship.RelationshipId,
                    new DateOnly(2026, 7, 1),
                    1,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(400, beforeInvalidEnd.StatusCode);

        var listed = await alpha.Relationships.ListAsync("org_alpha", CancellationToken.None);
        Assert.Equal(3, listed.Count);
        Assert.All(listed, item => Assert.Equal("org_alpha", item.SourceOrganizationId));
        Assert.Contains(
            listed,
            item => item.RelationshipId == created.Relationship.RelationshipId
                && item.Status == OrganizationRelationshipStatuses.Ended);

        // The other organization does not see alpha's outgoing relationship rows.
        using var beta = new OrganizationModuleDatabaseContext(path, "org_beta");
        Assert.Empty(await beta.Relationships.ListAsync("org_beta", CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            beta.Relationships.GetAsync(
                "org_alpha", created.Relationship.RelationshipId, CancellationToken.None));
    }

    [Fact]
    public async Task Store_rejects_cross_organization_access_for_every_unit_and_relationship_method()
    {
        using var database = new SqliteTestDatabase("storyforge-structure-store-isolation");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");

        string alphaRoot;
        string betaRoot;
        string betaRelationshipId;
        using (var alpha = new OrganizationModuleDatabaseContext(path, "org_alpha"))
        {
            alphaRoot = (await CreateUnitAsync(
                alpha,
                "Alpha root",
                null,
                new DateOnly(2026, 1, 1))).Unit.UnitId;
        }

        using (var beta = new OrganizationModuleDatabaseContext(path, "org_beta"))
        {
            betaRoot = (await CreateUnitAsync(
                beta,
                "Beta root",
                null,
                new DateOnly(2026, 1, 1))).Unit.UnitId;
            var relationship = await beta.Relationships.CreateAsync(
                new OrganizationRelationshipCreate(
                    "org_beta",
                    "org_alpha",
                    OrganizationRelationshipTypes.Partner,
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner",
                    null),
                CancellationToken.None);
            betaRelationshipId = relationship.Relationship.RelationshipId;
        }

        using var alphaContext = OrganizationModuleDatabase.CreateDbContext(path);
        alphaContext.UseScope(DataScope.ForOrganization("org_alpha"));
        var alphaRepo = new OrganizationStructureRepository(alphaContext);
        var now = Now;
        var betaUnitCreate = new OrganizationUnitCreate(
            "org_beta",
            null,
            OrganizationUnitTypes.Team,
            "Cross create",
            null,
            null,
            new DateOnly(2026, 1, 1),
            "user_owner");
        var betaUnitUpdate = new OrganizationUnitUpdate(
            "org_beta",
            betaRoot,
            OrganizationUnitTypes.Team,
            "Cross update",
            null,
            null,
            new DateOnly(2026, 2, 1),
            "user_owner",
            1);
        var betaUnitMove = new OrganizationUnitMove(
            "org_beta",
            betaRoot,
            null,
            new DateOnly(2026, 2, 1),
            "user_owner",
            1);
        var betaUnitArchive = new OrganizationUnitArchive(
            "org_beta",
            betaRoot,
            new DateOnly(2026, 2, 1),
            "user_owner",
            1);
        var betaRelationshipCreate = new OrganizationRelationshipCreate(
            "org_beta",
            "org_alpha",
            OrganizationRelationshipTypes.Supplier,
            new DateOnly(2026, 1, 1),
            null,
            "user_owner",
            null);
        var betaRelationshipEnd = new OrganizationRelationshipEnd(
            "org_beta",
            betaRelationshipId,
            new DateOnly(2026, 2, 1),
            1,
            "user_owner");

        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.CreateUnitAsync(betaUnitCreate, now, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.UpdateUnitAsync(betaUnitUpdate, now, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.MoveUnitAsync(betaUnitMove, now, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.ArchiveUnitAsync(betaUnitArchive, now, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetUnitAsync("org_beta", betaRoot, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.ListUnitsAsync("org_beta", true, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetSubtreeAsync("org_beta", betaRoot, true, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetAncestorsAsync("org_beta", betaRoot, true, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetUnitAtDateAsync(
                "org_beta",
                betaRoot,
                new DateOnly(2026, 1, 15),
                CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.ListUnitsAtDateAsync(
                "org_beta",
                new DateOnly(2026, 1, 15),
                true,
                CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetHistoryAsync("org_beta", betaRoot, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.CreateRelationshipAsync(
                betaRelationshipCreate,
                now,
                CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.EndRelationshipAsync(
                betaRelationshipEnd,
                now,
                CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.GetRelationshipAsync(
                "org_beta",
                betaRelationshipId,
                CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            alphaRepo.ListRelationshipsAsync("org_beta", CancellationToken.None));

        // Correct scope with another organization's identifiers returns no rows.
        Assert.Null(await alphaRepo.GetUnitAsync(
            "org_alpha", betaRoot, CancellationToken.None));
        Assert.Empty(await alphaRepo.GetSubtreeAsync(
            "org_alpha", betaRoot, true, CancellationToken.None));
        Assert.Empty(await alphaRepo.GetAncestorsAsync(
            "org_alpha", betaRoot, true, CancellationToken.None));
        Assert.Null(await alphaRepo.GetUnitAtDateAsync(
            "org_alpha",
            betaRoot,
            new DateOnly(2026, 1, 15),
            CancellationToken.None));
        Assert.Empty(await alphaRepo.GetHistoryAsync(
            "org_alpha", betaRoot, CancellationToken.None));
        Assert.Null(await alphaRepo.GetRelationshipAsync(
            "org_alpha", betaRelationshipId, CancellationToken.None));
        Assert.Null(await alphaRepo.EndRelationshipAsync(
            new OrganizationRelationshipEnd(
                "org_alpha",
                betaRelationshipId,
                new DateOnly(2026, 2, 1),
                1,
                "user_owner"),
            now,
            CancellationToken.None));
        var crossParent = await Assert.ThrowsAsync<OrganizationNotFoundException>(() =>
            alphaRepo.CreateUnitAsync(
                new OrganizationUnitCreate(
                    "org_alpha",
                    betaRoot,
                    OrganizationUnitTypes.Team,
                    "Cross parent",
                    null,
                    null,
                    new DateOnly(2026, 1, 1),
                    "user_owner"),
                now,
                CancellationToken.None));
        Assert.Equal(
            OrganizationStructureErrorCodes.UnitParentNotFound,
            crossParent.Code);
        var crossMove = await Assert.ThrowsAsync<OrganizationNotFoundException>(() =>
            alphaRepo.MoveUnitAsync(
                new OrganizationUnitMove(
                    "org_alpha",
                    alphaRoot,
                    betaRoot,
                    new DateOnly(2026, 2, 1),
                    "user_owner",
                    1),
                now,
                CancellationToken.None));
        Assert.Equal(
            OrganizationStructureErrorCodes.UnitParentNotFound,
            crossMove.Code);

        using var unscoped = OrganizationModuleDatabase.CreateDbContext(path);
        var unscopedRepo = new OrganizationStructureRepository(unscoped);
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.ListUnitsAsync("org_alpha", true, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.GetSubtreeAsync(
                "org_alpha", alphaRoot, true, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.ListUnitsAtDateAsync(
                "org_alpha",
                new DateOnly(2026, 1, 15),
                true,
                CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.GetHistoryAsync(
                "org_alpha", alphaRoot, CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.ListRelationshipsAsync("org_alpha", CancellationToken.None));
        await Assert.ThrowsAsync<DataScopeException>(() =>
            unscopedRepo.GetRelationshipAsync(
                "org_alpha", betaRelationshipId, CancellationToken.None));
    }

    private static void ExecuteDatabaseSql(string databasePath, string sql)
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

    private static long CountTables(string databasePath, params string[] tables)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        var names = string.Join(
            ",",
            tables.Select(table => $"'{table}'"));
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ({names});";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static long CountRows(string databasePath, string table)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
