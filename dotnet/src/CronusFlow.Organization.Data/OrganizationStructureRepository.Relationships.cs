using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationStructureRepository
{
    public async Task<OrganizationRelationshipRecord> CreateRelationshipAsync(
        OrganizationRelationshipCreate create,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var targetId = OrganizationRules.RequireOrganizationId(create.TargetOrganizationId);
        if (string.Equals(organizationId, targetId, StringComparison.Ordinal))
        {
            throw new OrganizationValidationException(
                "An organization cannot have a relationship with itself.",
                OrganizationStructureErrorCodes.RelationshipSelf);
        }

        var relationshipType = OrganizationStructureRules.RequireRelationshipType(
            create.RelationshipType);
        var effectiveFrom = OrganizationStructureRules.RequireDate(
            create.EffectiveFrom,
            "effectiveFrom");
        OrganizationStructureRules.RequireDateOrder(
            effectiveFrom,
            create.EffectiveTo,
            OrganizationStructureErrorCodes.RelationshipEffectiveDate);
        var notes = OrganizationStructureRules.NormalizeNotes(create.Notes);
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            if (!await TargetOrganizationExistsAsync(targetId, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new OrganizationNotFoundException(
                    $"Target organization '{targetId}' was not found.",
                    OrganizationStructureErrorCodes.RelationshipTargetNotFound);
            }

            var duplicate = await _context.Relationships
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.TargetOrganizationId == targetId
                        && item.RelationshipType == relationshipType
                        && item.Status == OrganizationRelationshipStatuses.Active,
                    cancellationToken)
                .ConfigureAwait(false);
            if (duplicate)
            {
                throw new OrganizationConflictException(
                    "An active relationship of this type already exists between these organizations.",
                    OrganizationStructureErrorCodes.RelationshipAlreadyExists);
            }

            var entity = new OrganizationRelationshipEntity
            {
                RelationshipId = OrganizationStructureRules.NewRelationshipId(),
                OrganizationId = organizationId,
                TargetOrganizationId = targetId,
                RelationshipType = relationshipType,
                EffectiveFrom = effectiveFrom,
                EffectiveTo = create.EffectiveTo,
                Status = OrganizationRelationshipStatuses.Active,
                Notes = notes,
                CreatedAt = now,
                UpdatedAt = now,
                RowVersion = 1,
            };
            _context.Relationships.Add(entity);
            await SaveRelationshipAsync(
                    cancellationToken,
                    "An active relationship of this type already exists between these organizations.",
                    OrganizationStructureErrorCodes.RelationshipAlreadyExists)
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationRelationshipRecord?> EndRelationshipAsync(
        OrganizationRelationshipEnd end,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = OrganizationRules.RequireOrganizationId(end.OrganizationId);
        var relationshipId = OrganizationStructureRules.RequireRelationshipId(
            end.RelationshipId);
        var effectiveTo = OrganizationStructureRules.RequireDate(
            end.EffectiveTo,
            "effectiveTo");
        var expectedRowVersion = OrganizationStructureRules.RequireRowVersion(
            end.ExpectedRowVersion,
            "rowVersion");

        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var entity = await _context.Relationships
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.RelationshipId == relationshipId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                return null;
            }

            if (!string.Equals(
                    entity.Status,
                    OrganizationRelationshipStatuses.Active,
                    StringComparison.Ordinal))
            {
                throw new OrganizationConflictException(
                    "The relationship has already ended.",
                    OrganizationStructureErrorCodes.RelationshipEnded);
            }

            if (entity.RowVersion != expectedRowVersion)
            {
                throw new OrganizationConflictException(
                    "The relationship changed since it was read.",
                    OrganizationErrorCodes.RowVersionConflict);
            }

            if (effectiveTo <= entity.EffectiveFrom)
            {
                throw new OrganizationValidationException(
                    "effectiveTo must be later than effectiveFrom.",
                    OrganizationStructureErrorCodes.RelationshipEffectiveDate);
            }

            entity.Status = OrganizationRelationshipStatuses.Ended;
            entity.EffectiveTo = effectiveTo;
            entity.UpdatedAt = now;
            entity.RowVersion = checked(entity.RowVersion + 1);
            await SaveRelationshipAsync(
                    cancellationToken,
                    "The relationship changed since it was read.",
                    OrganizationErrorCodes.RowVersionConflict)
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationRelationshipRecord?> GetRelationshipAsync(
        string organizationId,
        string relationshipId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireRelationshipId(relationshipId);
        RequireOrganizationScope(org);
        var entity = await _context.Relationships
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.RelationshipId == id,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationRelationshipRecord>> ListRelationshipsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        RequireOrganizationScope(org);
        var rows = await _context.Relationships
            .AsNoTracking()
            .Where(item => item.OrganizationId == org)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.RelationshipId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    private async Task SaveRelationshipAsync(
        CancellationToken cancellationToken,
        string uniqueMessage,
        string uniqueCode)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            throw new OrganizationConflictException(
                "The relationship changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(uniqueMessage, uniqueCode);
            }

            if (exception.InnerException is SqliteException
                {
                    SqliteErrorCode: 19,
                    Message: var message,
                }
                && message.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationNotFoundException(
                    "The target organization was not found.",
                    OrganizationStructureErrorCodes.RelationshipTargetNotFound);
            }

            throw new OrganizationValidationException(
                "The relationship record violates a schema constraint.");
        }
    }

    private async Task<bool> TargetOrganizationExistsAsync(
        string targetOrganizationId,
        CancellationToken cancellationToken)
    {
        var previousScope = _context.ActiveScope;
        _context.UseScope(_trustedScopes.CreateScope("organization-purge"));
        try
        {
            return await _context.Organizations
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == targetOrganizationId
                        && item.Status != OrganizationStatuses.Removed,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (previousScope is not null)
            {
                _context.UseScope(previousScope);
            }
        }
    }

    private static OrganizationRelationshipRecord ToRecord(
        OrganizationRelationshipEntity entity) =>
        new(
            entity.RelationshipId,
            entity.OrganizationId,
            entity.TargetOrganizationId,
            entity.RelationshipType,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.Status,
            entity.Notes,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);
}
