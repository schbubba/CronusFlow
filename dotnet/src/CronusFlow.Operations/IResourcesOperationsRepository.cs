namespace CronusFlow.Operations;

/// <summary>EF-free asynchronous contract for Operations calendar and resource repositories.</summary>
public interface IResourcesOperationsRepository
{
    Task<OrganizationTimeZoneRecord> GetOrganizationTimeZoneAsync(string organizationId, CancellationToken cancellationToken);
    Task<OrganizationTimeZoneChangeResult> SetOrganizationTimeZoneAsync(string organizationId, string? timeZone, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<OperationsCalendarRecord>> ListCalendarsAsync(string organizationId, CancellationToken cancellationToken);
    Task<OperationsCalendarRecord?> GetCalendarAsync(string organizationId, string calendarId, CancellationToken cancellationToken);
    Task<OperationsCalendarChangeResult> CreateCalendarAsync(string organizationId, OperationsCalendarWriteInput input, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<ResourceTypeRecord>> ListResourceTypesAsync(string organizationId, CancellationToken cancellationToken);
    Task<ResourceTypeRecord?> GetResourceTypeAsync(string organizationId, string resourceTypeId, CancellationToken cancellationToken);
    Task<ResourceTypeChangeResult> CreateResourceTypeAsync(string organizationId, ResourceTypeWriteInput input, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyList<ResourceRecord>> ListResourcesAsync(string organizationId, string? status, CancellationToken cancellationToken);
    Task<ResourceRecord?> GetResourceAsync(string organizationId, string resourceId, CancellationToken cancellationToken);
    Task<ResourceChangeResult> CreateResourceAsync(string organizationId, ResourceWriteInput input, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ResourceAvailabilityRecord> GetResourceAvailabilityAsync(string organizationId, string resourceId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset asOf, CancellationToken cancellationToken);
    Task<ReservationSetRecord> HoldReservationSetAsync(string organizationId, ReservationSetCreateInput input, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ReservationSetRecord?> GetReservationSetAsync(string organizationId, string reservationSetId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReservationSetRecord>> ListReservationSetsAsync(string organizationId, string? resourceId, DateTimeOffset? from, DateTimeOffset? to, string? status, DateTimeOffset? asOf, int limit, CancellationToken cancellationToken);
    Task<ReservationSetChangeResult?> ConfirmReservationSetAsync(string organizationId, string reservationSetId, int? expectedVersion, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<ReservationSetChangeResult?> CancelReservationSetAsync(string organizationId, string reservationSetId, string? reasonCode, int? expectedVersion, OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> ExpireReservationHoldsAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<BottleneckViewRecord> GetBottleneckViewAsync(string organizationId, DateTimeOffset asOf, CancellationToken cancellationToken);
    Task<AtRiskViewRecord> GetAtRiskViewAsync(string organizationId, DateTimeOffset asOf, CancellationToken cancellationToken);
    Task<CommitmentRiskEvaluationResult> EvaluateCommitmentRiskAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
