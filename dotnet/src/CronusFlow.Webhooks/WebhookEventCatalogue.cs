namespace CronusFlow.Webhooks;

/// <summary>
/// One approved platform event type. <see cref="DataFields"/> is null for
/// Operations business events because their data is the already validated
/// business-event payload; run events list the only data keys they may carry.
/// </summary>
public sealed record WebhookEventCatalogueEntry(
    string Type,
    string Source,
    string Description,
    IReadOnlyList<string>? DataFields);

/// <summary>
/// The closed v1 platform event catalogue. Adding a type is a catalogue change
/// with tests and docs; existing subscriptions never receive new types
/// automatically, and no wildcard exists.
/// </summary>
public static class WebhookEventCatalogue
{
    public const int SchemaVersion = WebhookLimits.SchemaVersion;
    public const int MaxEnvelopeBytes = WebhookLimits.MaxEnvelopeBytes;

    public const string SourceRun = "run";
    public const string SourceOperations = "operations";

    private static readonly string[] RunEventDataFields =
    [
        "runSequence",
        "status",
        "workflowId",
        "workflowVersion",
        "waitingStepId",
    ];

    private static readonly WebhookEventCatalogueEntry[] CatalogueEntries =
    [
        new("run.queued", SourceRun, "A workflow run was queued.", RunEventDataFields),
        new("run.started", SourceRun, "Workflow run execution started.", RunEventDataFields),
        new(
            "run.waiting_for_approval",
            SourceRun,
            "A workflow step is waiting for a human approval decision.",
            RunEventDataFields),
        new(
            "run.resumed",
            SourceRun,
            "A waiting workflow run resumed after approval or resume.",
            RunEventDataFields),
        new(
            "run.changes_requested",
            SourceRun,
            "A reviewer requested changes to a waiting workflow run.",
            RunEventDataFields),
        new("run.succeeded", SourceRun, "A workflow run succeeded.", RunEventDataFields),
        new("run.failed", SourceRun, "A workflow run failed.", RunEventDataFields),
        new("run.cancelled", SourceRun, "A workflow run was cancelled.", RunEventDataFields),
        .. OperationsEvents(
            "operation.created",
            "operation.updated",
            "operation.state_changed",
            "operation.closed",
            "operation.cancelled",
            "operation.link.created",
            "operation.link.removed"),
        .. OperationsEvents(
            "work_item.created",
            "work_item.updated",
            "work_item.status_changed",
            "work_item.assigned",
            "work_item.reassigned",
            "work_item.completed",
            "work_item.cancelled",
            "work_item.dependency_added",
            "work_item.dependency_removed",
            "work_item.decision_requested"),
        .. OperationsEvents(
            "decision.recorded",
            "commitment.created",
            "commitment.due_changed",
            "commitment.fulfilled",
            "commitment.cancelled",
            "commitment.at_risk",
            "commitment.breached"),
        .. OperationsEvents(
            "reservation.created",
            "reservation.changed",
            "reservation.cancelled",
            "party.created",
            "party.updated",
            "team.created",
            "team.updated",
            "team.disabled",
            "queue.created",
            "queue.updated",
            "queue.disabled"),
        .. OperationsEvents("trigger.failed", "rule.run.failed"),
    ];

    private static readonly HashSet<string> EventTypes =
        CatalogueEntries.Select(entry => entry.Type).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlyList<WebhookEventCatalogueEntry> Entries => CatalogueEntries;

    public static bool Contains(string? eventType) =>
        eventType is not null && EventTypes.Contains(eventType);

    public static WebhookEventCatalogueEntry? Find(string? eventType) =>
        eventType is null
            ? null
            : CatalogueEntries.FirstOrDefault(entry =>
                string.Equals(entry.Type, eventType, StringComparison.Ordinal));

    private static IEnumerable<WebhookEventCatalogueEntry> OperationsEvents(params string[] types) =>
        types.Select(type => new WebhookEventCatalogueEntry(
            type,
            SourceOperations,
            $"Operations business event '{type}'.",
            DataFields: null));
}
