using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.Workforce;

namespace StoryForge.App.Workforce;

/// <summary>Writes workforce domain events to audit.db for the host.</summary>
internal sealed class WorkforceAuditSink : IWorkforceAuditSink
{
    private readonly AuditTrail? _audit;

    public WorkforceAuditSink(AuditTrail? audit)
    {
        _audit = audit;
    }

    public Task RecordAsync(
        WorkforceDomainEvent domainEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        cancellationToken.ThrowIfCancellationRequested();
        if (_audit is null)
        {
            return Task.CompletedTask;
        }

        var metadata = JsonSerializer.SerializeToElement(
            new
            {
                organizationId = domainEvent.OrganizationId,
                entityType = domainEvent.EntityType,
                entityId = domainEvent.EntityId,
                action = domainEvent.Action,
                source = domainEvent.Source,
            },
            AuditContract.Json);
        var actorType = domainEvent.ActorPrincipalId.StartsWith("agent", StringComparison.OrdinalIgnoreCase)
            ? "agent"
            : domainEvent.ActorPrincipalId.StartsWith("service", StringComparison.OrdinalIgnoreCase)
                || domainEvent.ActorPrincipalId.StartsWith("svc", StringComparison.OrdinalIgnoreCase)
                ? "service"
                : "human";
        var actor = new AuditActorRef(
            actorType,
            domainEvent.ActorPrincipalId,
            domainEvent.ActorPrincipalId);
        _audit.Record(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            domainEvent.EventType,
            "workforce",
            domainEvent.OccurredAt,
            "success",
            "info",
            actor,
            null,
            new AuditTargetRef(domainEvent.EntityType, domainEvent.EntityId),
            domainEvent.Action,
            domainEvent.Reason,
            metadata,
            new AuditSourceRef(AuditService.HostProducer),
            domainEvent.OrganizationId));
        return Task.CompletedTask;
    }
}
