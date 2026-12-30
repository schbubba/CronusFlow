namespace StoryForge.Organization;

/// <summary>
/// Organization registry aggregate repository. Every call requires an active
/// organization-scoped data context matching the organization named by the
/// operation, and fails closed when the scope is missing or differs. No EF Core
/// or provider type appears here.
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

    Task<OrganizationRecord?> GetForSyncAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationRecord>> ListForReconciliationAsync(
        CancellationToken cancellationToken);

    Task<OrganizationBackfillResult> BackfillFromSecurityAsync(
        IReadOnlyList<OrganizationSecurityProjection> projections,
        CancellationToken cancellationToken);

    Task<OrganizationRecord?> ApplySecurityProjectionAsync(
        OrganizationSecurityProjection projection,
        string eventType,
        CancellationToken cancellationToken);

    Task<bool> DeleteSecurityProjectionAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task EnqueueSyncEventAsync(
        string organizationId,
        string direction,
        string eventType,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationSyncOutboxMessage>> ListPendingSyncAsync(
        int limit,
        CancellationToken cancellationToken);

    Task<int> CountPendingSyncAsync(CancellationToken cancellationToken);

    Task MarkSyncProcessedAsync(
        string organizationId,
        string outboxId,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken);

    Task RecordSyncFailureAsync(
        string organizationId,
        string outboxId,
        string error,
        CancellationToken cancellationToken);

    Task<int> PruneProcessedSyncAsync(
        DateTimeOffset processedBefore,
        int limit,
        CancellationToken cancellationToken);
}
