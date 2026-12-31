using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationScopingTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static OrganizationRecord NewRecord(string organizationId) =>
        new(
            organizationId,
            "Scoped organization",
            null,
            "Scoped description",
            null,
            OrganizationStatuses.Active,
            null,
            null,
            Now,
            Now,
            1);

    [Fact]
    public async Task Repository_requires_matching_organization_scope_and_fails_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-scope");
        var coordinator = new StoryForgeSchemaCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, database.DataDirectory));
        await coordinator.InitializeAsync(
            [OrganizationModuleDatabase.CreateDescriptor()],
            CancellationToken.None);
        var path = Path.Combine(
            database.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);

        using (var unscoped = OrganizationModuleDatabase.CreateDbContext(path))
        {
            var repository = new OrganizationRepository(unscoped);
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.CreateAsync(NewRecord("org_alpha"), CancellationToken.None));
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.GetAsync("org_alpha", CancellationToken.None));
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.UpdateProfileAsync(
                    "org_alpha",
                    new OrganizationProfileUpdate("Missing scope", null, null, null, null, null),
                    1,
                    Now.AddMinutes(1),
                    CancellationToken.None));
        }

        using (var alphaSeed = OrganizationModuleDatabase.CreateDbContext(path))
        {
            alphaSeed.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(alphaSeed);
            await repository.CreateAsync(NewRecord("org_alpha"), CancellationToken.None);
        }

        using (var betaSeed = OrganizationModuleDatabase.CreateDbContext(path))
        {
            betaSeed.UseScope(DataScope.ForOrganization("org_beta"));
            var repository = new OrganizationRepository(betaSeed);
            await repository.CreateAsync(NewRecord("org_beta"), CancellationToken.None);
        }

        using (var alphaContext = OrganizationModuleDatabase.CreateDbContext(path))
        {
            alphaContext.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(alphaContext);
            var own = await repository.UpdateProfileAsync(
                "org_alpha",
                new OrganizationProfileUpdate(
                    "Alpha edited",
                    null,
                    "Alpha edited description",
                    null,
                    null,
                    null),
                1,
                Now.AddMinutes(5),
                CancellationToken.None);
            Assert.NotNull(own);

            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.GetAsync("org_beta", CancellationToken.None));
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.CreateAsync(NewRecord("org_gamma"), CancellationToken.None));
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.UpdateProfileAsync(
                    "org_beta",
                    new OrganizationProfileUpdate(
                        "Cross-tenant write",
                        null,
                        null,
                        null,
                        null,
                        null),
                    1,
                    Now.AddMinutes(6),
                    CancellationToken.None));

            // The EF query filter also hides organization B rows, and the
            // persistence guard rejects writes that name organization B.
            Assert.Null(await alphaContext.Organizations
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.OrganizationId == "org_beta"));
            alphaContext.Organizations.Add(new OrganizationEntity
            {
                OrganizationId = "org_beta",
                DisplayName = "Cross-tenant insert",
                Status = OrganizationStatuses.Active,
                CreatedAt = Now,
                UpdatedAt = Now,
                RowVersion = 1,
            });
            await Assert.ThrowsAsync<DataScopeException>(
                () => alphaContext.SaveChangesAsync());
        }

        using (var trustedContext = OrganizationModuleDatabase.CreateDbContext(path))
        {
            trustedContext.UseScope(
                OrganizationModuleDatabase.CreateHostTrustedScopeSource()
                    .CreateScope("recovery"));
            var repository = new OrganizationRepository(trustedContext);
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.GetAsync("org_alpha", CancellationToken.None));
        }

        using (var removedContext = OrganizationModuleDatabase.CreateDbContext(path))
        {
            removedContext.UseScope(DataScope.ForOrganization(
                "org_alpha",
                OrganizationAvailability.SoftRemoved));
            var repository = new OrganizationRepository(removedContext);
            await Assert.ThrowsAsync<DataScopeException>(
                () => repository.GetAsync("org_alpha", CancellationToken.None));
        }

        using (var betaContext = OrganizationModuleDatabase.CreateDbContext(path))
        {
            betaContext.UseScope(DataScope.ForOrganization("org_beta"));
            var repository = new OrganizationRepository(betaContext);
            var beta = await repository.GetAsync("org_beta", CancellationToken.None);
            Assert.NotNull(beta);
            Assert.Equal("Scoped organization", beta.DisplayName);
            Assert.Equal("Scoped description", beta.Description);
            Assert.Equal(1, beta.RowVersion);
        }
    }
}
