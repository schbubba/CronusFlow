using System.Globalization;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationRepository
{
    private const int MaxSyncErrorLength = 500;

    public async Task<OrganizationRecord?> GetForSyncAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        UseTrustedScope("background-worker", org);
        var entity = await _context.Organizations
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == org, cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }

    public async Task<IReadOnlyList<OrganizationRecord>> ListForReconciliationAsync(
        CancellationToken cancellationToken)
    {
        UseTrustedScope("recovery");
        return await _context.Organizations
            .AsNoTracking()
            .OrderBy(item => item.OrganizationId)
            .Select(item => item.ToRecord())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationBackfillResult> BackfillFromSecurityAsync(
        IReadOnlyList<OrganizationSecurityProjection> projections,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projections);
        var normalized = new Dictionary<string, OrganizationSecurityProjection>(StringComparer.Ordinal);
        foreach (var projection in projections)
        {
            var clean = NormalizeProjection(projection);
            if (!normalized.TryAdd(clean.OrganizationId, clean))
            {
                throw new OrganizationValidationException(
                    "A security organization projection contains duplicate organizationId values.");
            }
        }

        UseTrustedScope("recovery");
        var existingRows = await _context.Organizations
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existingById = existingRows.ToDictionary(
            item => item.OrganizationId,
            StringComparer.Ordinal);
        var outboxRows = await _context.SyncOutbox
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var pendingProfileOrganizationIds = outboxRows
            .Where(item =>
                string.Equals(item.State, "pending", StringComparison.Ordinal)
                && string.Equals(
                    item.Direction,
                    OrganizationSyncDirections.OrganizationToSecurity,
                    StringComparison.Ordinal)
                && string.Equals(
                    item.EventType,
                    OrganizationSyncEventTypes.Profile,
                    StringComparison.Ordinal))
            .Select(item => item.OrganizationId)
            .ToHashSet(StringComparer.Ordinal);
        var created = 0;
        var updated = 0;
        var unchanged = 0;
        var deleted = 0;

        foreach (var projection in normalized.Values)
        {
            if (!existingById.TryGetValue(projection.OrganizationId, out var entity))
            {
                _context.Organizations.Add(ToEntity(projection));
                created++;
                continue;
            }

            // A pending organization-to-security profile edit that could not
            // be dispatched must not be overwritten by an older security copy.
            if (!ApplyProjection(
                    entity,
                    projection,
                    profileOnly: false,
                    respectProfileTimestamp: pendingProfileOrganizationIds.Contains(
                        projection.OrganizationId)))
            {
                unchanged++;
            }
            else
            {
                updated++;
            }
        }

        foreach (var (organizationId, entity) in existingById)
        {
            if (normalized.ContainsKey(organizationId))
            {
                continue;
            }

            _context.Organizations.Remove(entity);
            foreach (var outbox in outboxRows.Where(item =>
                         string.Equals(item.OrganizationId, organizationId, StringComparison.Ordinal)))
            {
                _context.SyncOutbox.Remove(outbox);
            }

            deleted++;
        }

        if (created > 0 || updated > 0 || deleted > 0)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return new OrganizationBackfillResult(created, updated, unchanged, deleted);
    }

    public async Task<OrganizationRecord?> ApplySecurityProjectionAsync(
        OrganizationSecurityProjection projection,
        string eventType,
        CancellationToken cancellationToken)
    {
        var clean = NormalizeProjection(projection);
        if (eventType is not (OrganizationSyncEventTypes.Profile or OrganizationSyncEventTypes.Status))
        {
            throw new OrganizationValidationException(
                "Only profile and status projections can be applied to the organization registry.");
        }

        UseTrustedScope("background-worker");
        var entity = await _context.Organizations
            .SingleOrDefaultAsync(
                item => item.OrganizationId == clean.OrganizationId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            entity = ToEntity(clean);
            _context.Organizations.Add(entity);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return entity.ToRecord();
        }

        var profileOnly = string.Equals(
            eventType,
            OrganizationSyncEventTypes.Status,
            StringComparison.Ordinal);
        if (!ApplyProjection(entity, clean, profileOnly))
        {
            return entity.ToRecord();
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<bool> DeleteSecurityProjectionAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        UseTrustedScope("background-worker");
        var entity = await _context.Organizations
            .SingleOrDefaultAsync(item => item.OrganizationId == org, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return false;
        }

        _context.Organizations.Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task EnqueueSyncEventAsync(
        string organizationId,
        string direction,
        string eventType,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var cleanDirection = RequireSyncDirection(direction);
        var cleanEventType = RequireSyncEventType(cleanDirection, eventType);
        var timestamp = OrganizationRules.RequireTimestamp(occurredAt, "occurredAt");
        UseTrustedScope("background-worker");
        _context.SyncOutbox.Add(new OrganizationSyncOutboxEntity
        {
            OutboxId = NewOutboxId(),
            OrganizationId = org,
            Direction = cleanDirection,
            EventType = cleanEventType,
            State = "pending",
            Attempts = 0,
            OccurredAt = timestamp,
            CreatedAt = timestamp,
        });
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrganizationSyncOutboxMessage>> ListPendingSyncAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        var bounded = OrganizationRules.RequireListLimit(limit);
        UseTrustedScope("recovery");
        return await _context.SyncOutbox
            .AsNoTracking()
            .Where(item => item.State == "pending")
            .OrderBy(item => item.Sequence)
            .Take(bounded)
            .Select(item => new OrganizationSyncOutboxMessage(
                item.OutboxId,
                item.OrganizationId,
                item.Direction,
                item.EventType,
                item.Attempts,
                item.LastError,
                item.OccurredAt,
                item.CreatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> CountPendingSyncAsync(CancellationToken cancellationToken)
    {
        UseTrustedScope("recovery");
        return await _context.SyncOutbox
            .AsNoTracking()
            .CountAsync(item => item.State == "pending", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task MarkSyncProcessedAsync(
        string organizationId,
        string outboxId,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = RequireOutboxId(outboxId);
        var timestamp = OrganizationRules.RequireTimestamp(processedAt, "processedAt");
        UseTrustedScope("background-worker", org);
        var entity = await _context.SyncOutbox
            .SingleOrDefaultAsync(
                item => item.OutboxId == id && item.OrganizationId == org,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        entity.State = "processed";
        entity.ProcessedAt = timestamp;
        entity.LastError = null;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordSyncFailureAsync(
        string organizationId,
        string outboxId,
        string error,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = RequireOutboxId(outboxId);
        UseTrustedScope("background-worker", org);
        var entity = await _context.SyncOutbox
            .SingleOrDefaultAsync(
                item => item.OutboxId == id && item.OrganizationId == org,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        entity.Attempts = checked(entity.Attempts + 1);
        entity.LastError = NormalizeSyncError(error);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PruneProcessedSyncAsync(
        DateTimeOffset processedBefore,
        int limit,
        CancellationToken cancellationToken)
    {
        var cutoff = OrganizationRules.RequireTimestamp(processedBefore, "processedBefore");
        var bounded = OrganizationRules.RequireListLimit(limit);
        UseTrustedScope("recovery");
        var rows = await _context.SyncOutbox
            .Where(item => item.State == "processed"
                && item.ProcessedAt != null
                && item.ProcessedAt < cutoff)
            .OrderBy(item => item.Sequence)
            .Take(bounded)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return 0;
        }

        _context.SyncOutbox.RemoveRange(rows);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count;
    }

    private static OrganizationEntity ToEntity(OrganizationSecurityProjection projection) =>
        new()
        {
            OrganizationId = projection.OrganizationId,
            DisplayName = projection.DisplayName,
            Description = projection.Description,
            Status = projection.Status,
            CreatedAt = projection.CreatedAt,
            UpdatedAt = projection.UpdatedAt,
            RowVersion = 1,
        };

    private static bool ApplyProjection(
        OrganizationEntity entity,
        OrganizationSecurityProjection projection,
        bool profileOnly,
        bool respectProfileTimestamp = true)
    {
        var changed = false;
        var applyProfile = !respectProfileTimestamp
            || projection.UpdatedAt >= entity.UpdatedAt;
        if (!profileOnly)
        {
            if (applyProfile)
            {
                if (!string.Equals(entity.DisplayName, projection.DisplayName, StringComparison.Ordinal))
                {
                    entity.DisplayName = projection.DisplayName;
                    changed = true;
                }

                if (!string.Equals(entity.Description, projection.Description, StringComparison.Ordinal))
                {
                    entity.Description = projection.Description;
                    changed = true;
                }

                if (entity.CreatedAt != projection.CreatedAt)
                {
                    entity.CreatedAt = projection.CreatedAt;
                    changed = true;
                }

                if (entity.UpdatedAt != projection.UpdatedAt)
                {
                    entity.UpdatedAt = projection.UpdatedAt;
                    changed = true;
                }
            }

            // Status remains security-owned even when a newer registry profile
            // edit keeps its display name and description.
            if (!string.Equals(entity.Status, projection.Status, StringComparison.Ordinal))
            {
                entity.Status = projection.Status;
                changed = true;
            }
        }
        else
        {
            if (!string.Equals(entity.Status, projection.Status, StringComparison.Ordinal))
            {
                entity.Status = projection.Status;
                changed = true;
            }

            if (projection.UpdatedAt > entity.UpdatedAt)
            {
                entity.UpdatedAt = projection.UpdatedAt;
                changed = true;
            }
        }

        if (changed)
        {
            entity.RowVersion = checked(entity.RowVersion + 1);
        }

        return changed;
    }

    private static OrganizationSecurityProjection NormalizeProjection(
        OrganizationSecurityProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        var organizationId = OrganizationRules.RequireOrganizationId(projection.OrganizationId);
        var displayName = OrganizationRules.RequireDisplayName(projection.DisplayName);
        var description = OrganizationRules.NormalizeDescription(projection.Description);
        var status = OrganizationRules.RequireStatus(projection.Status);
        var createdAt = OrganizationRules.RequireTimestamp(projection.CreatedAt, "createdAt");
        var updatedAt = OrganizationRules.RequireTimestamp(projection.UpdatedAt, "updatedAt");
        if (updatedAt < createdAt)
        {
            throw new OrganizationValidationException("updatedAt cannot precede createdAt.");
        }

        return new OrganizationSecurityProjection(
            organizationId,
            displayName,
            description,
            status,
            createdAt,
            updatedAt);
    }

    private static string RequireSyncDirection(string direction)
    {
        if (!OrganizationSyncDirections.IsValid(direction))
        {
            throw new OrganizationValidationException(
                "The synchronization direction is not supported.");
        }

        return direction;
    }

    private static string RequireSyncEventType(string direction, string eventType)
    {
        if (!OrganizationSyncEventTypes.IsValidFor(direction, eventType))
        {
            throw new OrganizationValidationException(
                "The synchronization event type is not valid for this direction.");
        }

        return eventType;
    }

    private static string RequireOutboxId(string outboxId)
    {
        if (string.IsNullOrWhiteSpace(outboxId)
            || outboxId.Length > OrganizationLimits.MaxOrganizationIdLength
            || outboxId.Any(char.IsControl))
        {
            throw new OrganizationValidationException("outboxId is invalid.");
        }

        return outboxId;
    }

    private static string NormalizeSyncError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "Synchronization failed.";
        }

        var clean = new string(error
            .Where(character => !char.IsControl(character))
            .ToArray()).Trim();
        if (clean.Length == 0)
        {
            return "Synchronization failed.";
        }

        return clean.Length <= MaxSyncErrorLength
            ? clean
            : clean[..MaxSyncErrorLength];
    }

    private static string NewOutboxId() =>
        "osync_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
}
