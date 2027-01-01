using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationRepository :
    IOrganizationRepository,
    IOrganizationAdministrationRepository
{
    private readonly OrganizationDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public OrganizationRepository(
        OrganizationDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context;
        _trustedScopes = trustedScopes ?? OrganizationModuleDatabase.CreateHostTrustedScopeSource();
    }

    public async Task<OrganizationRecord> CreateAsync(
        OrganizationRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = OrganizationRules.RequireOrganizationId(record.OrganizationId);
        var displayName = OrganizationRules.RequireDisplayName(record.DisplayName);
        var legalName = OrganizationRules.NormalizeLegalName(record.LegalName);
        var description = OrganizationRules.NormalizeDescription(record.Description);
        var kind = OrganizationRules.NormalizeKind(record.OrganizationKind);
        var status = OrganizationRules.RequireStatus(record.Status);
        var timeZone = OrganizationRules.NormalizeTimeZone(record.TimeZone);
        var defaultLocale = OrganizationRules.NormalizeDefaultLocale(record.DefaultLocale);
        var createdAt = OrganizationRules.RequireTimestamp(record.CreatedAt, "createdAt");
        var updatedAt = OrganizationRules.RequireTimestamp(record.UpdatedAt, "updatedAt");
        if (updatedAt < createdAt)
        {
            throw new OrganizationValidationException("updatedAt cannot precede createdAt.");
        }

        var rowVersion = record.RowVersion < 1
            ? 1
            : OrganizationRules.RequireRowVersion(record.RowVersion);

        RequireOrganizationScope(organizationId);
        var entity = new OrganizationEntity
        {
            OrganizationId = organizationId,
            DisplayName = displayName,
            LegalName = legalName,
            Description = description,
            OrganizationKind = kind,
            Status = status,
            TimeZone = timeZone,
            DefaultLocale = defaultLocale,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            RowVersion = rowVersion,
        };
        _context.Organizations.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An organization with this organizationId already exists.",
                OrganizationErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<OrganizationRecord?> GetAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        RequireOrganizationScope(org);
        var entity = await _context.Organizations
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == org, cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }

    public async Task<OrganizationRecord?> UpdateProfileAsync(
        string organizationId,
        OrganizationProfileUpdate update,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var displayName = OrganizationRules.RequireDisplayName(update.DisplayName);
        var legalName = OrganizationRules.NormalizeLegalName(update.LegalName);
        var description = OrganizationRules.NormalizeDescription(update.Description);
        var kind = OrganizationRules.NormalizeKind(update.OrganizationKind);
        var timeZone = OrganizationRules.NormalizeTimeZone(update.TimeZone);
        var defaultLocale = OrganizationRules.NormalizeDefaultLocale(update.DefaultLocale);
        var version = OrganizationRules.RequireRowVersion(expectedRowVersion);
        var timestamp = OrganizationRules.RequireTimestamp(updatedAt, "updatedAt");

        RequireOrganizationScope(org);
        var entity = await _context.Organizations
            .SingleOrDefaultAsync(item => item.OrganizationId == org, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        if (entity.RowVersion != version)
        {
            throw new OrganizationConflictException(
                "The organization changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }

        if (timestamp < entity.CreatedAt)
        {
            throw new OrganizationValidationException("updatedAt cannot precede createdAt.");
        }

        var profileChanged =
            !string.Equals(entity.DisplayName, displayName, StringComparison.Ordinal)
            || !string.Equals(entity.Description, description, StringComparison.Ordinal);
        entity.DisplayName = displayName;
        entity.LegalName = legalName;
        entity.Description = description;
        entity.OrganizationKind = kind;
        entity.TimeZone = timeZone;
        entity.DefaultLocale = defaultLocale;
        entity.UpdatedAt = timestamp;
        entity.RowVersion = checked(version + 1);
        if (profileChanged)
        {
            _context.SyncOutbox.Add(new OrganizationSyncOutboxEntity
            {
                OutboxId = NewOutboxId(),
                OrganizationId = org,
                Direction = OrganizationSyncDirections.OrganizationToSecurity,
                EventType = OrganizationSyncEventTypes.Profile,
                State = "pending",
                Attempts = 0,
                OccurredAt = timestamp,
                CreatedAt = timestamp,
            });
        }

        await SaveAsync(
                cancellationToken,
                concurrencyMessage: "The organization changed since it was read.",
                concurrencyCode: OrganizationErrorCodes.RowVersionConflict)
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<IReadOnlyList<OrganizationRecord>> ListAllAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        var bounded = OrganizationRules.RequireListLimit(limit);
        UseTrustedScope("recovery");
        return await _context.Organizations
            .AsNoTracking()
            .OrderBy(item => item.OrganizationId)
            .Take(bounded)
            .Select(item => item.ToRecord())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> PurgeAllDataAsync(CancellationToken cancellationToken)
    {
        UseTrustedScope("organization-purge");
        await _context.Set<TemplateInstantiationEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateUpdateProposalEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<OrganizationTemplateAdoptionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateUnitResponsibilityEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplatePositionResponsibilityEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateRoleResponsibilityEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateRoleAuthorityEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateWorkforceRequirementEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplatePolicyAssociationEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateWorkflowAssociationEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateScheduleExpectationEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateJobDefinitionDutyEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplatePositionDefinitionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateRoleDefinitionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateResponsibilityDefinitionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateJobDefinitionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateUnitDefinitionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<OrganizationTemplateVersionEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<OrganizationTemplateEntity>()
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.ResponsibilityAssignments
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.RoleAssignments
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.RoleResponsibilities
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.RoleAuthorities
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Responsibilities
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Roles
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Authorities
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Relationships
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.UnitHistory
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.UnitClosure
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Units
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        var rows = await _context.Organizations
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var outbox = await _context.SyncOutbox
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _context.Organizations.RemoveRange(rows);
        _context.SyncOutbox.RemoveRange(outbox);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count;
    }

    private void RequireOrganizationScope(string organizationId) =>
        DataScopeGuard.ValidateOrganizationScope(_context.ActiveScope, organizationId);

    private void UseTrustedScope(string name, string? organizationId = null) =>
        _context.UseScope(_trustedScopes.CreateScope(name, organizationId));

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? uniqueMessage = null,
        string uniqueCode = OrganizationErrorCodes.Conflict,
        string? concurrencyMessage = null,
        string concurrencyCode = OrganizationErrorCodes.RowVersionConflict)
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
                concurrencyMessage ?? "The organization changed since it was read.",
                concurrencyCode);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.SqliteErrorCode == 19
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(
                    uniqueMessage ?? "An organization with this organizationId already exists.",
                    uniqueCode);
            }

            throw new OrganizationValidationException(
                "The organization record violates a schema constraint.");
        }
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };
}

internal static class OrganizationMappings
{
    internal static OrganizationRecord ToRecord(this OrganizationEntity entity) =>
        new(
            entity.OrganizationId,
            entity.DisplayName,
            entity.LegalName,
            entity.Description,
            entity.OrganizationKind,
            entity.Status,
            entity.TimeZone,
            entity.DefaultLocale,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);
}
