using Microsoft.Data.Sqlite;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationStructurePropertyTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static string DbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, OrganizationModuleDatabase.DatabaseFileName);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeSchemaCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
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

    private static async Task<string> CreateUnitAsync(
        OrganizationModuleDatabaseContext context,
        string? parentUnitId,
        string name)
    {
        var created = await context.Units.CreateAsync(
                new OrganizationUnitCreate(
                    context.OrganizationId,
                    parentUnitId,
                    OrganizationUnitTypes.Team,
                    name,
                    null,
                    null,
                    new DateOnly(2026, 1, 1),
                    "user_owner"),
                CancellationToken.None)
            .ConfigureAwait(false);
        return created.Unit.UnitId;
    }

    private sealed class OrganizationModuleDatabaseContext : IDisposable
    {
        public OrganizationModuleDatabaseContext(string path, string organizationId)
        {
            OrganizationId = organizationId;
            Db = OrganizationModuleDatabase.CreateDbContext(path);
            Db.UseScope(DataScope.ForOrganization(organizationId));
            Repository = new OrganizationStructureRepository(Db);
            Units = new OrganizationUnitService(Repository);
        }

        public string OrganizationId { get; }

        public OrganizationDbContext Db { get; }

        public OrganizationStructureRepository Repository { get; }

        public OrganizationUnitService Units { get; }

        public void Dispose() => Db.Dispose();
    }

    [Theory]
    [InlineData(20261230)]
    [InlineData(20261231)]
    public async Task Random_unit_trees_and_moves_preserve_closure_and_history_invariants(
        int seed)
    {
        using var database = new SqliteTestDatabase($"storyforge-structure-property-{seed}");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");

        string betaRoot;
        using (var beta = new OrganizationModuleDatabaseContext(path, "org_beta"))
        {
            betaRoot = await CreateUnitAsync(beta, null, "Beta root");
        }

        using var context = new OrganizationModuleDatabaseContext(path, "org_alpha");
        var random = new Random(seed);
        var rootId = await CreateUnitAsync(context, null, "Root 0");
        var unitIds = new List<string> { rootId };
        await AssertStructureInvariantsAsync(path, "org_alpha", context.Repository);

        for (var index = 1; index < 10; index++)
        {
            var parent = unitIds[random.Next(unitIds.Count)];
            var created = await CreateUnitAsync(context, parent, $"Unit {index}");
            unitIds.Add(created);
            context.Db.ChangeTracker.Clear();
            await AssertStructureInvariantsAsync(path, "org_alpha", context.Repository);
        }

        // Rejected cycle attempts must leave closure and history untouched.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var withParent = unitIds
                .Where(id => id != rootId)
                .ToArray();
            var descendant = withParent[random.Next(withParent.Length)];
            var parents = await LoadParentsAsync(context.Repository, "org_alpha");
            var ancestor = parents[descendant]!;
            var current = await context.Repository.GetUnitAsync(
                "org_alpha",
                ancestor,
                CancellationToken.None);
            Assert.NotNull(current);
            var cycle = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                context.Units.MoveAsync(
                    new OrganizationUnitMove(
                        "org_alpha",
                        ancestor,
                        descendant,
                        new DateOnly(2026, 1, 1).AddDays(2 + attempt),
                        "user_owner",
                        current!.RowVersion),
                    CancellationToken.None));
            Assert.Equal(OrganizationStructureErrorCodes.UnitCycle, cycle.Code);
            context.Db.ChangeTracker.Clear();
            await AssertStructureInvariantsAsync(path, "org_alpha", context.Repository);

            var selfMove = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                context.Units.MoveAsync(
                    new OrganizationUnitMove(
                        "org_alpha",
                        descendant,
                        descendant,
                        new DateOnly(2026, 1, 1).AddDays(10 + attempt),
                        "user_owner",
                        1),
                    CancellationToken.None));
            Assert.Equal(OrganizationStructureErrorCodes.UnitCycle, selfMove.Code);
            context.Db.ChangeTracker.Clear();
        }

        var movedCount = 0;
        for (var step = 0; step < 16; step++)
        {
            var parents = await LoadParentsAsync(context.Repository, "org_alpha");
            var activeIds = parents.Keys.ToArray();
            var sourceId = activeIds[random.Next(activeIds.Length)];
            var source = await context.Repository.GetUnitAsync(
                "org_alpha",
                sourceId,
                CancellationToken.None);
            Assert.NotNull(source);
            var descendantIds = DescendantsOf(sourceId, parents);
            string? newParentId = null;
            var foundCandidate = false;
            for (var probe = 0; probe < 12; probe++)
            {
                var candidate = random.Next(activeIds.Length + 1);
                var parent = candidate == activeIds.Length
                    ? null
                    : activeIds[candidate];
                if (parent == sourceId
                    || (parent is not null && descendantIds.Contains(parent))
                    || string.Equals(parent, source.ParentUnitId, StringComparison.Ordinal))
                {
                    continue;
                }

                var sourceHeight = descendantIds.Count == 0
                    ? 0
                    : descendantIds.Max(id => DepthOf(id, parents) - DepthOf(sourceId, parents));
                var requiredDepth = parent is null
                    ? sourceHeight
                    : DepthOf(parent, parents) + 1 + sourceHeight;
                if (requiredDepth > OrganizationStructureLimits.MaxDepthEdges)
                {
                    continue;
                }

                newParentId = parent;
                foundCandidate = true;
                break;
            }

            if (!foundCandidate)
            {
                continue;
            }

            var moved = await context.Units.MoveAsync(
                new OrganizationUnitMove(
                    "org_alpha",
                    sourceId,
                    newParentId,
                    new DateOnly(2026, 1, 1).AddDays(40 + step),
                    "user_owner",
                    source!.RowVersion),
                CancellationToken.None);
            Assert.Equal(newParentId, moved.Unit.ParentUnitId);
            movedCount++;
            context.Db.ChangeTracker.Clear();
            await AssertStructureInvariantsAsync(path, "org_alpha", context.Repository);
        }

        Assert.True(movedCount > 0, "The deterministic move sequence made no moves.");

        using var betaCheck = new OrganizationModuleDatabaseContext(path, "org_beta");
        var betaUnits = await betaCheck.Repository.ListUnitsAsync(
            "org_beta",
            includeArchived: true,
            CancellationToken.None);
        var betaOnly = Assert.Single(betaUnits);
        Assert.Equal(betaRoot, betaOnly.UnitId);
        Assert.Equal(
            1,
            CountClosureRows(path, "org_beta"));
        var alphaClosure = ReadClosure(path, "org_alpha");
        Assert.DoesNotContain(
            alphaClosure,
            row => row.Ancestor == betaRoot || row.Descendant == betaRoot);
    }

    private static async Task<Dictionary<string, string?>> LoadParentsAsync(
        OrganizationStructureRepository repository,
        string organizationId)
    {
        var units = await repository.ListUnitsAsync(
            organizationId,
            includeArchived: true,
            CancellationToken.None);
        return units.ToDictionary(
            item => item.UnitId,
            item => item.ParentUnitId,
            StringComparer.Ordinal);
    }

    private static async Task AssertStructureInvariantsAsync(
        string path,
        string organizationId,
        OrganizationStructureRepository repository)
    {
        var units = await repository.ListUnitsAsync(
            organizationId,
            includeArchived: true,
            CancellationToken.None);
        var parents = units.ToDictionary(
            item => item.UnitId,
            item => item.ParentUnitId,
            StringComparer.Ordinal);
        var expected = new HashSet<(string Ancestor, string Descendant, int Depth)>();
        foreach (var unit in units)
        {
            var current = unit.UnitId;
            var depth = 0;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current is not null)
            {
                Assert.True(
                    visited.Add(current),
                    $"Cycle detected while walking parents from {unit.UnitId}.");
                Assert.True(
                    depth <= OrganizationStructureLimits.MaxDepthEdges,
                    $"Closure depth exceeded for {unit.UnitId}.");
                expected.Add((current, unit.UnitId, depth));
                current = parents.GetValueOrDefault(current);
                depth++;
            }
        }

        var actual = ReadClosure(path, organizationId);
        Assert.True(
            expected.SetEquals(actual),
            $"Closure mismatch for {organizationId}: expected {expected.Count}, "
            + $"actual {actual.Count}.");
        foreach (var unit in units)
        {
            Assert.Contains((unit.UnitId, unit.UnitId, 0), actual);
        }

        foreach (var unit in units)
        {
            var pathToRoot = new List<string>();
            var current = unit.UnitId;
            while (current is not null)
            {
                pathToRoot.Add(current);
                current = parents.GetValueOrDefault(current);
            }

            pathToRoot.Reverse();
            var subtree = await repository.GetSubtreeAsync(
                organizationId,
                unit.UnitId,
                includeArchived: true,
                CancellationToken.None);
            Assert.Equal(
                DescendantsOf(unit.UnitId, parents)
                    .Append(unit.UnitId)
                    .Order(StringComparer.Ordinal),
                subtree.Select(item => item.UnitId).Order(StringComparer.Ordinal));

            var ancestorsWithSelf = await repository.GetAncestorsAsync(
                organizationId,
                unit.UnitId,
                includeSelf: true,
                CancellationToken.None);
            Assert.Equal(
                pathToRoot,
                ancestorsWithSelf.Select(item => item.UnitId).ToArray());
            var ancestorsWithoutSelf = await repository.GetAncestorsAsync(
                organizationId,
                unit.UnitId,
                includeSelf: false,
                CancellationToken.None);
            Assert.Equal(
                pathToRoot.Take(pathToRoot.Count - 1).ToArray(),
                ancestorsWithoutSelf.Select(item => item.UnitId).ToArray());

            var history = await repository.GetHistoryAsync(
                organizationId,
                unit.UnitId,
                CancellationToken.None);
            Assert.NotEmpty(history);
            for (var index = 0; index < history.Count; index++)
            {
                var entry = history[index];
                Assert.True(entry.ValidTo is null || entry.ValidTo > entry.ValidFrom);
                if (index + 1 < history.Count)
                {
                    Assert.Equal(entry.ValidTo, history[index + 1].ValidFrom);
                    Assert.NotNull(entry.ValidTo);
                }
            }

            Assert.Null(history[^1].ValidTo);
            Assert.Equal(unit.Name, history[^1].Name);
            Assert.Equal(unit.ParentUnitId, history[^1].ParentUnitId);
            Assert.Equal(unit.Status, history[^1].Status);
        }
    }

    private static HashSet<string> DescendantsOf(
        string ancestorId,
        Dictionary<string, string?> parents)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unitId in parents.Keys)
        {
            var current = parents.GetValueOrDefault(unitId);
            var visited = new HashSet<string>(StringComparer.Ordinal) { unitId };
            while (current is not null && visited.Add(current))
            {
                if (string.Equals(current, ancestorId, StringComparison.Ordinal))
                {
                    result.Add(unitId);
                    break;
                }

                current = parents.GetValueOrDefault(current);
            }
        }

        return result;
    }

    private static int DepthOf(
        string unitId,
        Dictionary<string, string?> parents)
    {
        var depth = 0;
        var current = unitId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (current is not null && visited.Add(current))
        {
            var parent = parents.GetValueOrDefault(current);
            if (parent is null)
            {
                break;
            }

            depth++;
            current = parent;
        }

        return depth;
    }

    private static HashSet<(string Ancestor, string Descendant, int Depth)> ReadClosure(
        string path,
        string organizationId)
    {
        var rows = new HashSet<(string Ancestor, string Descendant, int Depth)>();
        using var connection = OpenConnection(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ancestor_unit_id, descendant_unit_id, depth
            FROM organization_unit_closure
            WHERE organization_id = $org;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return rows;
    }

    private static long CountClosureRows(
        string path,
        string organizationId)
    {
        using var connection = OpenConnection(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM organization_unit_closure
            WHERE organization_id = $org;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static SqliteConnection OpenConnection(string path)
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
}
