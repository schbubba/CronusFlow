using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    public async Task<WebhookInboundEndpointRecord> CreateInboundEndpointAsync(
        WebhookInboundEndpointRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = WebhookStoreRules.RequireOrganization(record.OrganizationId);
        var endpointId = WebhookValidation.RequireSafeId(record.EndpointId, "endpointId");
        var name = WebhookValidation.NormalizeName(record.Name);
        var projectId = WebhookValidation.RequireSafeId(record.ProjectId, "projectId");
        var workflowId = WebhookValidation.RequireSafeId(record.WorkflowId, "workflowId");
        var workflowVersion = WebhookValidation.ValidateWorkflowVersion(record.WorkflowVersion);
        var serviceIdentityId = WebhookValidation.RequireSafeId(record.ServiceIdentityId, "serviceIdentityId");
        var mappingJson = WebhookStoreRules.ValidateStoredMapping(record.InputMappingJson);
        if (!WebhookSecretReferences.IsValidForInboundEndpoint(record.SecretReference, organizationId, endpointId))
        {
            throw new WebhookValidationException(
                "secretReference must be a canonical vault://webhooks/inbound reference for this endpoint.");
        }

        var status = WebhookStoreRules.NormalizeManageableStatus(record.Status);
        var maxBodyBytes = WebhookValidation.ValidateBodyBytes(record.MaxBodyBytes);
        var rateLimit = WebhookValidation.ValidateRateLimit(record.RateLimitPerMinute);
        var replayWindow = WebhookValidation.ValidateReplayWindow(record.ReplayWindowSeconds);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        var secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(record.SecretUpdatedAt);
        if (record.DeletedAt is not null)
        {
            throw new WebhookValidationException("A new inbound endpoint cannot be deleted.");
        }

        UseOrganizationScope(organizationId);
        _context.InboundEndpoints.Add(new WebhookInboundEndpointEntity
        {
            OrganizationId = organizationId,
            EndpointId = endpointId,
            Name = name,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            ServiceIdentityId = serviceIdentityId,
            InputMappingJson = mappingJson,
            SecretReference = record.SecretReference,
            Status = status,
            MaxBodyBytes = maxBodyBytes,
            RateLimitPerMinute = rateLimit,
            ReplayWindowSeconds = replayWindow,
            Version = version,
            SecretUpdatedAt = secretUpdatedAt,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        });
        await SaveAsync(
            cancellationToken,
            $"An inbound endpoint named '{name}' already exists.").ConfigureAwait(false);
        return record with
        {
            OrganizationId = organizationId,
            EndpointId = endpointId,
            Name = name,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            ServiceIdentityId = serviceIdentityId,
            InputMappingJson = mappingJson,
            Status = status,
            MaxBodyBytes = maxBodyBytes,
            RateLimitPerMinute = rateLimit,
            ReplayWindowSeconds = replayWindow,
            Version = version,
            SecretUpdatedAt = secretUpdatedAt,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        };
    }

    public async Task<WebhookInboundEndpointRecord?> GetInboundEndpointAsync(
        string organizationId,
        string endpointId,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        UseOrganizationScope(organizationId);
        var entity = await _context.InboundEndpoints
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || (!includeDeleted && entity.Status == WebhookInboundEndpointStatuses.Deleted))
        {
            return null;
        }

        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<WebhookInboundEndpointRecord>> ListInboundEndpointsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        UseOrganizationScope(organizationId);
        var rows = await _context.InboundEndpoints
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.Status != WebhookInboundEndpointStatuses.Deleted)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.EndpointId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<WebhookInboundEndpointRecord?> UpdateInboundEndpointAsync(
        string organizationId,
        string endpointId,
        WebhookInboundEndpointUpdate update,
        int expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        if (expectedVersion < 1)
        {
            throw new WebhookValidationException("expectedVersion must be positive.");
        }

        UseOrganizationScope(organizationId);
        var entity = await _context.InboundEndpoints
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status == WebhookInboundEndpointStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new WebhookVersionConflictException("The inbound endpoint changed since it was read.");
        }

        var name = update.Name is null ? entity.Name : WebhookValidation.NormalizeName(update.Name);
        var projectId = update.ProjectId is null
            ? entity.ProjectId
            : WebhookValidation.RequireSafeId(update.ProjectId, "projectId");
        var workflowId = update.WorkflowId is null
            ? entity.WorkflowId
            : WebhookValidation.RequireSafeId(update.WorkflowId, "workflowId");
        var workflowVersion = update.WorkflowVersion is null
            ? entity.WorkflowVersion
            : WebhookValidation.ValidateWorkflowVersion(update.WorkflowVersion);
        var serviceIdentityId = update.ServiceIdentityId is null
            ? entity.ServiceIdentityId
            : WebhookValidation.RequireSafeId(update.ServiceIdentityId, "serviceIdentityId");
        var mappingJson = update.InputMappingJson is null
            ? entity.InputMappingJson
            : WebhookStoreRules.ValidateStoredMapping(update.InputMappingJson);
        var status = update.Status is null
            ? entity.Status
            : WebhookStoreRules.NormalizeManageableStatus(update.Status);
        var maxBodyBytes = update.MaxBodyBytes is null
            ? entity.MaxBodyBytes
            : WebhookValidation.ValidateBodyBytes(update.MaxBodyBytes);
        var rateLimit = update.RateLimitPerMinute is null
            ? entity.RateLimitPerMinute
            : WebhookValidation.ValidateRateLimit(update.RateLimitPerMinute);
        var replayWindow = update.ReplayWindowSeconds is null
            ? entity.ReplayWindowSeconds
            : WebhookValidation.ValidateReplayWindow(update.ReplayWindowSeconds);
        entity.Name = name;
        entity.ProjectId = projectId;
        entity.WorkflowId = workflowId;
        entity.WorkflowVersion = workflowVersion;
        entity.ServiceIdentityId = serviceIdentityId;
        entity.InputMappingJson = mappingJson;
        entity.Status = status;
        entity.MaxBodyBytes = maxBodyBytes;
        entity.RateLimitPerMinute = rateLimit;
        entity.ReplayWindowSeconds = replayWindow;
        entity.Version += 1;
        entity.UpdatedAt = now.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            $"An inbound endpoint named '{name}' already exists.").ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WebhookInboundEndpointRecord?> DeleteInboundEndpointAsync(
        string organizationId,
        string endpointId,
        int expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        UseOrganizationScope(organizationId);
        var entity = await _context.InboundEndpoints
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status == WebhookInboundEndpointStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new WebhookVersionConflictException("The inbound endpoint changed since it was read.");
        }

        var nowUtc = now.ToUniversalTime();
        entity.Status = WebhookInboundEndpointStatuses.Deleted;
        entity.Version += 1;
        entity.UpdatedAt = nowUtc;
        entity.DeletedAt = nowUtc;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WebhookInboundEndpointRecord?> SetInboundEndpointSecretStateAsync(
        string organizationId,
        string endpointId,
        DateTimeOffset? secretUpdatedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(secretUpdatedAt);
        UseOrganizationScope(organizationId);
        var entity = await _context.InboundEndpoints
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status == WebhookInboundEndpointStatuses.Deleted)
        {
            return null;
        }

        entity.SecretUpdatedAt = secretUpdatedAt;
        entity.Version += 1;
        entity.UpdatedAt = now.ToUniversalTime();
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task RestoreInboundEndpointAsync(
        WebhookInboundEndpointRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        UseTrustedScope("restore");
        var existing = await _context.InboundEndpoints
            .SingleOrDefaultAsync(
                item => item.OrganizationId == record.OrganizationId && item.EndpointId == record.EndpointId,
                cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            _context.InboundEndpoints.Add(new WebhookInboundEndpointEntity
            {
                OrganizationId = record.OrganizationId,
                EndpointId = record.EndpointId,
                Name = record.Name,
                ProjectId = record.ProjectId,
                WorkflowId = record.WorkflowId,
                WorkflowVersion = record.WorkflowVersion,
                ServiceIdentityId = record.ServiceIdentityId,
                InputMappingJson = record.InputMappingJson,
                SecretReference = record.SecretReference,
                Status = record.Status,
                MaxBodyBytes = record.MaxBodyBytes,
                RateLimitPerMinute = record.RateLimitPerMinute,
                ReplayWindowSeconds = record.ReplayWindowSeconds,
                Version = record.Version,
                SecretUpdatedAt = record.SecretUpdatedAt,
                CreatedAt = record.CreatedAt,
                UpdatedAt = record.UpdatedAt,
                DeletedAt = record.DeletedAt,
            });
        }
        else
        {
            existing.Name = record.Name;
            existing.ProjectId = record.ProjectId;
            existing.WorkflowId = record.WorkflowId;
            existing.WorkflowVersion = record.WorkflowVersion;
            existing.ServiceIdentityId = record.ServiceIdentityId;
            existing.InputMappingJson = record.InputMappingJson;
            existing.SecretReference = record.SecretReference;
            existing.Status = record.Status;
            existing.MaxBodyBytes = record.MaxBodyBytes;
            existing.RateLimitPerMinute = record.RateLimitPerMinute;
            existing.ReplayWindowSeconds = record.ReplayWindowSeconds;
            existing.Version = record.Version;
            existing.SecretUpdatedAt = record.SecretUpdatedAt;
            existing.CreatedAt = record.CreatedAt;
            existing.UpdatedAt = record.UpdatedAt;
            existing.DeletedAt = record.DeletedAt;
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteInboundEndpointForRollbackAsync(
        string organizationId,
        string endpointId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        UseTrustedScope("restore", organizationId);
        var entity = await _context.InboundEndpoints
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is not null)
        {
            _context.InboundEndpoints.Remove(entity);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
