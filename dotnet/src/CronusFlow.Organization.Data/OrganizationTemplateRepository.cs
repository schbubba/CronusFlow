using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationTemplateRepository : IOrganizationTemplateRepository
{
    private readonly OrganizationDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public OrganizationTemplateRepository(
        OrganizationDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _trustedScopes = trustedScopes ?? OrganizationModuleDatabase.CreateHostTrustedScopeSource();
    }

    public async Task<OrganizationTemplateRecord> CreateTemplateAsync(
        OrganizationTemplateRecord record,
        CancellationToken cancellationToken)
    {
        RequireOwnerWriteScope(record.OwnerOrganizationId);
        if (record.Visibility == OrganizationTemplateVisibilities.Platform
            && record.OwnerOrganizationId is not null)
        {
            throw new OrganizationTemplateValidationException(
                [new("visibility", "A platform template cannot have an owner organization.")]);
        }

        if (record.Visibility != OrganizationTemplateVisibilities.Platform
            && record.OwnerOrganizationId is null)
        {
            throw new OrganizationTemplateValidationException(
                [new("ownerOrganizationId", "A non-platform template requires an owner organization.")]);
        }

        var entity = new OrganizationTemplateEntity
        {
            TemplateId = record.TemplateId,
            OwnerOrganizationId = record.OwnerOrganizationId,
            Key = record.Key,
            Name = record.Name,
            Description = record.Description,
            Visibility = record.Visibility,
            Status = record.Status,
            LatestPublishedVersionNo = record.LatestPublishedVersionNo,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Set<OrganizationTemplateEntity>().Add(entity);
        await SaveAsync(
                cancellationToken,
                "A template with this key already exists for the owner.",
                OrganizationTemplateErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateRecord?> GetTemplateAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireReadScope(entity.OwnerOrganizationId);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationTemplateRecord>> ListTemplatesAsync(
        string? ownerOrganizationId,
        bool includePlatform,
        CancellationToken cancellationToken)
    {
        IQueryable<OrganizationTemplateEntity> query =
            _context.Set<OrganizationTemplateEntity>().AsNoTracking();
        if (ownerOrganizationId is not null)
        {
            RequireOrganizationScope(ownerOrganizationId);
            query = query.Where(item =>
                item.OwnerOrganizationId == ownerOrganizationId
                || (includePlatform
                    && item.OwnerOrganizationId == null
                    && item.Visibility == OrganizationTemplateVisibilities.Platform));
        }
        else
        {
            RequireTrustedOrOrganizationScope();
            if (!includePlatform)
            {
                query = query.Where(item =>
                    item.OwnerOrganizationId == null
                    && item.Visibility == OrganizationTemplateVisibilities.Platform);
            }
        }

        return await query
            .OrderBy(item => item.Name)
            .ThenBy(item => item.TemplateId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateRecord?> UpdateTemplateStatusAsync(
        string templateId,
        string status,
        DateTimeOffset updatedAt,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateEntity>()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireOwnerWriteScope(entity.OwnerOrganizationId);
        RequireVersion(entity.RowVersion, expectedRowVersion, "template");
        entity.Status = status;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task UpdateTemplateLatestVersionAsync(
        string templateId,
        int versionNo,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateEntity>()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireOwnerWriteScope(entity.OwnerOrganizationId);
        entity.LatestPublishedVersionNo = Math.Max(entity.LatestPublishedVersionNo, versionNo);
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(entity.RowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateVersionRecord> CreateVersionAsync(
        OrganizationTemplateVersionRecord record,
        CancellationToken cancellationToken)
    {
        var template = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.TemplateId == record.TemplateId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{record.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireOwnerWriteScope(template.OwnerOrganizationId);
        var entity = new OrganizationTemplateVersionEntity
        {
            TemplateVersionId = record.TemplateVersionId,
            TemplateId = record.TemplateId,
            VersionNo = record.VersionNo,
            Status = record.Status,
            Changelog = record.Changelog,
            ContentHash = record.ContentHash,
            PublishedAt = record.PublishedAt,
            PublishedByPrincipalId = record.PublishedByPrincipalId,
            CreatedAt = record.CreatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Set<OrganizationTemplateVersionEntity>().Add(entity);
        await SaveAsync(
                cancellationToken,
                "A template version with this number already exists.",
                OrganizationTemplateErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateVersionRecord?> GetVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateVersionEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        await RequireVersionReadScopeAsync(entity.TemplateId, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationTemplateVersionRecord>> ListVersionsAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var template = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireReadScope(template.OwnerOrganizationId);
        return await _context.Set<OrganizationTemplateVersionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .OrderBy(item => item.VersionNo)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateVersionRecord?> PublishVersionAsync(
        string templateVersionId,
        string contentHash,
        DateTimeOffset publishedAt,
        string principalId,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateVersionEntity>()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        await RequireVersionWriteScopeAsync(entity.TemplateId, cancellationToken).ConfigureAwait(false);
        RequireVersion(entity.RowVersion, expectedRowVersion, "template version");
        if (entity.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a draft template version can be published.",
                OrganizationTemplateErrorCodes.VersionNotDraft);
        }

        entity.Status = OrganizationTemplateVersionStatuses.Published;
        entity.ContentHash = contentHash;
        entity.PublishedAt = publishedAt;
        entity.PublishedByPrincipalId = principalId;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateVersionRecord?> DeleteDraftVersionAsync(
        string templateVersionId,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateVersionEntity>()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        await RequireVersionWriteScopeAsync(entity.TemplateId, cancellationToken).ConfigureAwait(false);
        RequireVersion(entity.RowVersion, expectedRowVersion, "template version");
        if (entity.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a draft template version can be deleted.",
                OrganizationTemplateErrorCodes.VersionImmutable);
        }

        var record = ToRecord(entity);
        await DeleteContentRowsAsync(templateVersionId, cancellationToken).ConfigureAwait(false);
        _context.Set<OrganizationTemplateVersionEntity>().Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }


    private async Task RequireVersionReadScopeAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var owner = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .Select(item => item.OwnerOrganizationId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        RequireReadScope(owner);
    }

    private async Task RequireVersionWriteScopeAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var template = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireOwnerWriteScope(template.OwnerOrganizationId);
    }

    private void RequireReadScope(string? ownerOrganizationId)
    {
        var scope = _context.ActiveScope;
        DataScopeGuard.ValidateScope(scope);
        if (ownerOrganizationId is null || scope!.IsTrusted)
        {
            scope!.EnsureOrganizationAccessible();
            return;
        }

        DataScopeGuard.ValidateOrganizationScope(scope, ownerOrganizationId);
    }

    private void RequireOwnerWriteScope(string? ownerOrganizationId)
    {
        var scope = _context.ActiveScope;
        DataScopeGuard.ValidateScope(scope);
        if (ownerOrganizationId is null)
        {
            if (!scope!.IsTrusted)
            {
                throw new DataScopeException(
                    "Platform templates require a host trusted scope.");
            }

            return;
        }

        DataScopeGuard.ValidateOrganizationScope(scope, ownerOrganizationId);
    }

    private void RequireTrustedOrOrganizationScope()
    {
        var scope = _context.ActiveScope;
        DataScopeGuard.ValidateScope(scope);
        scope!.EnsureOrganizationAccessible();
    }

    private void RequireOrganizationScope(string organizationId) =>
        DataScopeGuard.ValidateOrganizationScope(_context.ActiveScope, organizationId);

    private static void RequireVersion(int actual, int expected, string entity)
    {
        if (actual != expected)
        {
            throw new OrganizationConflictException(
                $"The {entity} changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
    }

    private void UseTrustedScope(string name, string? organizationId = null) =>
        _context.UseScope(_trustedScopes.CreateScope(name, organizationId));

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? uniqueMessage = null,
        string uniqueCode = OrganizationErrorCodes.Conflict)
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
                "The record changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(
                    uniqueMessage ?? "The record conflicts with an existing record.",
                    uniqueCode);
            }

            throw new OrganizationValidationException(
                "The template record violates a schema constraint.",
                OrganizationTemplateErrorCodes.ValidationFailed);
        }
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static string NewEntityId(string prefix) =>
        prefix + "_" + Guid.NewGuid().ToString("N");

    private static OrganizationTemplateRecord ToRecord(OrganizationTemplateEntity entity) =>
        new(
            entity.TemplateId,
            entity.OwnerOrganizationId,
            entity.Key,
            entity.Name,
            entity.Description,
            entity.Visibility,
            entity.Status,
            entity.LatestPublishedVersionNo,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static OrganizationTemplateVersionRecord ToRecord(
        OrganizationTemplateVersionEntity entity) =>
        new(
            entity.TemplateVersionId,
            entity.TemplateId,
            entity.VersionNo,
            entity.Status,
            entity.Changelog,
            entity.ContentHash,
            entity.PublishedAt,
            entity.PublishedByPrincipalId,
            entity.CreatedAt,
            entity.RowVersion);

    private static OrganizationTemplateAdoptionRecord ToRecord(
        OrganizationTemplateAdoptionEntity entity) =>
        new(
            entity.AdoptionId,
            entity.OrganizationId,
            entity.TemplateVersionId,
            entity.TemplateId,
            entity.AdoptedAt,
            entity.AdoptedByPrincipalId,
            entity.Status,
            entity.RowVersion);

    private static TemplateInstantiationRecord ToRecord(TemplateInstantiationEntity entity) =>
        new(
            entity.InstantiationId,
            entity.OrganizationId,
            entity.AdoptionId,
            entity.TemplateVersionId,
            entity.Mode,
            entity.StartedAt,
            entity.CompletedAt,
            entity.Status,
            entity.SummaryJson,
            entity.ActorPrincipalId);

    private static TemplateUpdateProposalRecord ToRecord(TemplateUpdateProposalEntity entity) =>
        new(
            entity.ProposalId,
            entity.OrganizationId,
            entity.AdoptionId,
            entity.FromVersionId,
            entity.ToVersionId,
            entity.Status,
            entity.DiffSummaryJson,
            entity.CreatedByPrincipalId,
            entity.ApprovedByPrincipalId,
            entity.CreatedAt,
            entity.DecidedAt,
            entity.RowVersion);
}
