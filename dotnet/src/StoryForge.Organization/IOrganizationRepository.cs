namespace StoryForge.Organization;

/// <summary>
/// Organization registry aggregate repository. Calls are scoped to the
/// organization named by the operation; no EF Core or provider type appears here.
/// </summary>
public interface IOrganizationRepository
{
    Task<OrganizationRecord> CreateAsync(
        OrganizationRecord record,
        CancellationToken cancellationToken);

    Task<OrganizationRecord?> GetAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<OrganizationRecord?> UpdateProfileAsync(
        string organizationId,
        OrganizationProfileUpdate update,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);
}

/// <summary>Trusted host-only administration operations for the organization registry.</summary>
public interface IOrganizationAdministrationRepository
{
    Task<IReadOnlyList<OrganizationRecord>> ListAllAsync(
        int limit,
        CancellationToken cancellationToken);

    Task<int> PurgeAllDataAsync(CancellationToken cancellationToken);
}
