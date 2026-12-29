using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class ResourcesRepository : IResourcesOperationsRepository
{
    public async Task<OrganizationTimeZoneRecord> GetOrganizationTimeZoneAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var entity = await context.OrganizationTimeZones.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null
            ? new OrganizationTimeZoneRecord(organizationId, OperationsTimeZones.Default, null, null)
            : ToOrganizationTimeZone(entity);
    }

    public async Task<OrganizationTimeZoneChangeResult> SetOrganizationTimeZoneAsync(
        string organizationId,
        string? timeZone,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return SetOrganizationTimeZone(organizationId, timeZone, actor, now);
    }

    public async Task<IReadOnlyList<OperationsCalendarRecord>> ListCalendarsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var rows = await context.Calendars.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToCalendarRecord)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.CalendarId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<OperationsCalendarRecord?> GetCalendarAsync(
        string organizationId,
        string calendarId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var entity = await context.Calendars.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.CalendarId == calendarId,
            cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToCalendarRecord(entity);
    }

    public async Task<OperationsCalendarChangeResult> CreateCalendarAsync(
        string organizationId,
        OperationsCalendarWriteInput input,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return CreateCalendar(organizationId, input, actor, now);
    }

    public async Task<IReadOnlyList<ResourceTypeRecord>> ListResourceTypesAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var rows = await context.ResourceTypes.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToResourceTypeRecord)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ResourceTypeId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<ResourceTypeRecord?> GetResourceTypeAsync(
        string organizationId,
        string resourceTypeId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var entity = await context.ResourceTypes.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.ResourceTypeId == resourceTypeId,
            cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToResourceTypeRecord(entity);
    }

    public async Task<ResourceTypeChangeResult> CreateResourceTypeAsync(
        string organizationId,
        ResourceTypeWriteInput input,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return CreateResourceType(organizationId, input, actor, now);
    }

    public async Task<IReadOnlyList<ResourceRecord>> ListResourcesAsync(
        string organizationId,
        string? status,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        var cleanStatus = string.IsNullOrWhiteSpace(status) ? null : RequireResourceStatus(status);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var types = await context.ResourceTypes.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var typeMap = types.ToDictionary(item => item.ResourceTypeId!, StringComparer.Ordinal);
        var rows = await context.Resources.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && (cleanStatus == null || item.Status == cleanStatus))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Where(item => typeMap.ContainsKey(item.ResourceTypeId))
            .Select(item => ToResourceRecord(item, typeMap[item.ResourceTypeId]))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ResourceId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<ResourceRecord?> GetResourceAsync(
        string organizationId,
        string resourceId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var entity = await context.Resources.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.ResourceId == resourceId,
            cancellationToken).ConfigureAwait(false);
        if (entity is null) return null;
        var type = await context.ResourceTypes.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.ResourceTypeId == entity.ResourceTypeId,
            cancellationToken).ConfigureAwait(false);
        return type is null ? null : ToResourceRecord(entity, type);
    }

    public async Task<ResourceChangeResult> CreateResourceAsync(
        string organizationId,
        ResourceWriteInput input,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return CreateResource(organizationId, input, actor, now);
    }

    public async Task<ResourceAvailabilityRecord> GetResourceAvailabilityAsync(
        string organizationId,
        string resourceId,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return GetResourceAvailability(organizationId, resourceId, from, to, asOf);
    }

    public async Task<ReservationSetRecord> HoldReservationSetAsync(
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return HoldReservationSet(organizationId, input, actor, now);
    }

    public async Task<ReservationSetRecord?> GetReservationSetAsync(
        string organizationId,
        string reservationSetId,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = OrganizationContext(organizationId);
        var entity = await context.ReservationSets.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.ReservationSetId == reservationSetId,
            cancellationToken).ConfigureAwait(false);
        if (entity is null) return null;
        var items = await context.Reservations.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.ReservationSetId == reservationSetId)
            .OrderBy(item => item.ResourceId).ThenBy(item => item.ReservationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return ToReservationSetRecord(entity, items);
    }

    public async Task<IReadOnlyList<ReservationSetRecord>> ListReservationSetsAsync(
        string organizationId,
        string? resourceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? status,
        DateTimeOffset? asOf,
        int limit,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return ListReservationSets(organizationId, resourceId, from, to, status, asOf, limit);
    }

    public async Task<ReservationSetChangeResult?> ConfirmReservationSetAsync(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return ConfirmReservationSet(organizationId, reservationSetId, expectedVersion, actor, now);
    }

    public async Task<ReservationSetChangeResult?> CancelReservationSetAsync(
        string organizationId,
        string reservationSetId,
        string? reasonCode,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return CancelReservationSet(organizationId, reservationSetId, reasonCode, expectedVersion, actor, now);
    }

    public async Task<int> ExpireReservationHoldsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return ExpireReservationHolds(now);
    }

    public async Task<BottleneckViewRecord> GetBottleneckViewAsync(
        string organizationId,
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return GetBottleneckView(organizationId, asOf);
    }

    public async Task<AtRiskViewRecord> GetAtRiskViewAsync(
        string organizationId,
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return GetAtRiskView(organizationId, asOf);
    }

    public async Task<CommitmentRiskEvaluationResult> EvaluateCommitmentRiskAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        return EvaluateCommitmentRisk(now);
    }
}
