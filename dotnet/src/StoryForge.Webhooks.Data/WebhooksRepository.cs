using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Webhooks.Data;

/// <summary>EF Core implementation of webhooks.db repositories and transactions.</summary>
internal sealed partial class WebhooksRepository :
    IWebhooksSubscriptionRepository,
    IWebhooksDeliveryRepository,
    IWebhooksInboundRepository,
    IWebhooksIdempotencyRepository,
    IWebhooksReadQueries
{
    private readonly WebhooksDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public WebhooksRepository(WebhooksDbContext context, TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context;
        _trustedScopes = trustedScopes ?? WebhooksModuleDatabase.CreateHostTrustedScopeSource();
    }

    private void UseOrganizationScope(string organizationId) =>
        _context.UseScope(DataScope.ForOrganization(organizationId));

    private void UseTrustedScope(string name, string? organizationId = null) =>
        _context.UseScope(_trustedScopes.CreateScope(name, organizationId));

    public async Task<IReadOnlyList<WebhookMigrationRecord>> AppliedMigrationsAsync(
        CancellationToken cancellationToken)
    {
        UseTrustedScope("recovery");
        var rows = await _context.Migrations
            .AsNoTracking()
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(item => new WebhookMigrationRecord(item.Version, item.Name, item.AppliedAt)).ToArray();
    }

    private static WebhookSubscriptionRecord ToRecord(WebhookSubscriptionEntity entity)
    {
        var eventTypes = System.Text.Json.JsonSerializer.Deserialize<string[]>(entity.EventTypesJson) ?? [];
        return new WebhookSubscriptionRecord(
            entity.OrganizationId,
            entity.SubscriptionId,
            entity.Name,
            entity.ProjectId,
            entity.TargetUrl,
            eventTypes,
            entity.SchemaVersion,
            entity.SecretReference,
            entity.Status,
            entity.Version,
            entity.SecretUpdatedAt,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.DeletedAt);
    }

    private static WebhookInboundEndpointRecord ToRecord(WebhookInboundEndpointEntity entity) =>
        new(
            entity.OrganizationId,
            entity.EndpointId,
            entity.Name,
            entity.ProjectId,
            entity.WorkflowId,
            entity.WorkflowVersion,
            entity.ServiceIdentityId,
            entity.InputMappingJson,
            entity.SecretReference,
            entity.Status,
            entity.MaxBodyBytes,
            entity.RateLimitPerMinute,
            entity.ReplayWindowSeconds,
            entity.Version,
            entity.SecretUpdatedAt,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.DeletedAt);

    private static WebhookIdempotencyRecord ToRecord(WebhookIdempotencyEntity entity) =>
        new(
            entity.OrganizationId,
            entity.IdempotencyKey,
            entity.RequestFingerprint,
            entity.ResponseStatus,
            entity.ResponseContentType,
            entity.ResponseLocation,
            entity.ResponseBody,
            entity.ResourceId,
            entity.CreatedAt);

    private static WebhookEventRecord ToRecord(WebhookEventEntity entity) =>
        new(
            entity.EventId,
            entity.OrganizationId,
            entity.ProjectId,
            entity.EventType,
            entity.SchemaVersion,
            entity.EventKey,
            entity.SubjectType,
            entity.SubjectId,
            entity.PayloadJson,
            entity.OccurredAt,
            entity.CapturedAt,
            entity.ExpiresAt);

    private static WebhookDeliveryRecord ToRecord(WebhookDeliveryEntity entity) =>
        new(
            entity.DeliveryId,
            entity.OrganizationId,
            entity.SubscriptionId,
            entity.EventId,
            entity.IdempotencyKey,
            entity.Status,
            entity.Attempts,
            entity.TimeoutSeconds,
            entity.LeaseOwner,
            entity.LeaseExpiresAt,
            entity.NextAttemptAt,
            entity.LastErrorCode,
            entity.LastError,
            entity.ResponseStatus,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.CompletedAt,
            entity.ExpiresAt);

    private static WebhookDeliveryExceptionRecord ToRecord(WebhookDeliveryExceptionEntity entity) =>
        new(
            entity.ExceptionId,
            entity.OrganizationId,
            entity.DeliveryId,
            entity.SubscriptionId,
            entity.Status,
            entity.ReasonCode,
            entity.Detail,
            entity.ResolutionNote,
            entity.CreatedAt,
            entity.ResolvedAt,
            entity.UpdatedAt);

    private static WebhookInboundReceiptRecord ToRecord(WebhookInboundReceiptEntity entity) =>
        new(
            entity.ReceiptId,
            entity.OrganizationId,
            entity.EndpointId,
            entity.EventId,
            entity.Status,
            entity.ReasonCode,
            entity.PayloadHash,
            entity.PayloadBytes,
            entity.TriggerId,
            entity.ReceivedAt,
            entity.ExpiresAt);

    private static WebhookInboundTriggerRecord ToRecord(WebhookInboundTriggerEntity entity) =>
        new(
            entity.TriggerId,
            entity.OrganizationId,
            entity.EndpointId,
            entity.ReceiptId,
            entity.EventId,
            entity.RequestKey,
            entity.ProjectId,
            entity.WorkflowId,
            entity.WorkflowVersion,
            entity.ServiceIdentityId,
            entity.MappedInputsJson,
            entity.Status,
            entity.Attempts,
            entity.LeaseOwner,
            entity.LeaseExpiresAt,
            entity.NextAttemptAt,
            entity.LastErrorCode,
            entity.LastError,
            entity.RunId,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.CompletedAt,
            entity.ExpiresAt);

    private static WebhookDeliveryEntity ToEntity(WebhookDeliveryRecord record) =>
        new()
        {
            DeliveryId = record.DeliveryId,
            OrganizationId = record.OrganizationId,
            SubscriptionId = record.SubscriptionId,
            EventId = record.EventId,
            IdempotencyKey = record.IdempotencyKey,
            Status = record.Status,
            Attempts = record.Attempts,
            TimeoutSeconds = record.TimeoutSeconds,
            LeaseOwner = record.LeaseOwner,
            LeaseExpiresAt = record.LeaseExpiresAt,
            NextAttemptAt = record.NextAttemptAt,
            LastErrorCode = record.LastErrorCode,
            LastError = record.LastError,
            ResponseStatus = record.ResponseStatus,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            CompletedAt = record.CompletedAt,
            ExpiresAt = record.ExpiresAt,
        };

    private static WebhookDeliveryExceptionEntity ToEntity(WebhookDeliveryExceptionRecord record) =>
        new()
        {
            ExceptionId = record.ExceptionId,
            OrganizationId = record.OrganizationId,
            DeliveryId = record.DeliveryId,
            SubscriptionId = record.SubscriptionId,
            Status = record.Status,
            ReasonCode = record.ReasonCode,
            Detail = record.Detail,
            ResolutionNote = record.ResolutionNote,
            CreatedAt = record.CreatedAt,
            ResolvedAt = record.ResolvedAt,
            UpdatedAt = record.UpdatedAt,
        };

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    public async Task SaveAsync(
        CancellationToken cancellationToken,
        string? uniqueMessage = null)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new WebhookVersionConflictException("The webhook record changed since it was read.");
        }
        catch (DbUpdateException exception) when (uniqueMessage is not null && IsUniqueViolation(exception))
        {
            throw new WebhookConflictException(uniqueMessage);
        }
        catch (DbUpdateException)
        {
            throw new WebhookConflictException("The webhook record conflicts with the current data.");
        }
    }
}
