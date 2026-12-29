using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Web.Reporting;
using StoryForge.App.Web.Workflows;
using StoryForge.Operations;
using StoryForge.Reporting;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Claims run-start requests from the operations outbox and sends them through
/// the host run-start boundary as the recorded actor. A lease prevents double
/// dispatch; retries are idempotent through the durable run request key.
/// </summary>
internal sealed class OperationsOutboxDispatcher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IOperationsStore _store;
    private readonly IHostRunStarter _hostRunStarter;
    private readonly OperationsAuditRecorder _audit;
    private readonly TimeSpan _leaseDuration;
    private readonly TimeSpan _initialRetryDelay;
    private readonly int _maxAttempts;
    private readonly IOperationsRunLinkReconciler _runLinkReconciler;
    private readonly ReportTriggerService? _reportTriggerService;
    private readonly string _leaseOwner =
        $"outbox:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly SemaphoreSlim _signal = new(0, 1);

    public OperationsOutboxDispatcher(
        IOperationsStore store,
        IHostRunStarter hostRunStarter,
        IOperationsRunLinkReconciler runLinkReconciler,
        AuditTrail? audit = null,
        TimeSpan? leaseDuration = null,
        TimeSpan? initialRetryDelay = null,
        int maxAttempts = 5,
        ReportTriggerService? reportTriggerService = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(hostRunStarter);
        ArgumentNullException.ThrowIfNull(runLinkReconciler);
        _store = store;
        _hostRunStarter = hostRunStarter;
        _audit = new OperationsAuditRecorder(audit);
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(30);
        _initialRetryDelay = initialRetryDelay ?? TimeSpan.FromSeconds(5);
        _maxAttempts = Math.Max(1, maxAttempts);
        _runLinkReconciler = runLinkReconciler;
        _reportTriggerService = reportTriggerService;
    }

    public void Notify()
    {
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
    }

    public async Task RunLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
                _runLinkReconciler.ReconcileLinkedRuns();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient storage failure must not stop the host loop;
                // the next tick retries dispatch and link reconciliation.
            }

            try
            {
                await _signal.WaitAsync(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken = default)
    {
        var processed = 0;
        for (var batch = 0; batch < 10; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            var claimed = _store.ClaimDueOutboxRequests(
                _leaseOwner,
                now + _leaseDuration,
                now,
                20);
            if (claimed.Count == 0)
            {
                break;
            }

            foreach (var request in claimed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DispatchOneAsync(request, cancellationToken).ConfigureAwait(false);
                processed++;
            }
        }

        if (_reportTriggerService is not null)
        {
            for (var batch = 0; batch < 10; batch++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var now = DateTimeOffset.UtcNow;
                var claimed = _store.ClaimDueReportOutboxRequests(
                    _leaseOwner,
                    now + _leaseDuration,
                    now,
                    20);
                if (claimed.Count == 0)
                {
                    break;
                }

                foreach (var request in claimed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await DispatchReportOneAsync(request, cancellationToken)
                        .ConfigureAwait(false);
                    processed++;
                }
            }
        }

        return processed;
    }

    private async Task DispatchReportOneAsync(
        ReportOutboxRecord request,
        CancellationToken cancellationToken)
    {
        var service = _reportTriggerService!;
        try
        {
            IReadOnlyDictionary<string, string?>? parameters = null;
            if (!string.IsNullOrWhiteSpace(request.ParametersJson))
            {
                parameters = JsonSerializer.Deserialize<Dictionary<string, string?>>(
                    request.ParametersJson, Json);
            }

            var submission = new ReportTriggerSubmission(
                request.OrganizationId,
                request.RequestKey,
                ReportTriggerKinds.OperationsRule,
                ReportTriggerSourceTypes.OperationsRule,
                request.RuleId,
                request.RuleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                request.ActionIndex,
                request.ProjectId,
                request.AuthorityUserId,
                request.OrganizationId,
                request.TriggeredAt,
                request.ReportKey,
                request.DefinitionVersion,
                request.TemplateKey,
                request.TemplateVersion,
                request.Format,
                parameters,
                request.TimeZone,
                request.Locale);
            var result = await Task.Run(
                () => service.Submit(submission, DateTimeOffset.UtcNow),
                cancellationToken).ConfigureAwait(false);
            CompleteReportDispatch(request, result.Job.GenerationId, DateTimeOffset.UtcNow);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _store.FailReportOutboxDispatch(
                request.OrganizationId,
                request.OutboxId,
                _leaseOwner,
                "dispatch.cancelled",
                retryable: true,
                _maxAttempts,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);
            throw;
        }
        catch (Exception exception)
        {
            var now = DateTimeOffset.UtcNow;
            var retryable = exception is not ReportingException and not JsonException;
            var errorCode = exception switch
            {
                ReportingException reporting when IsSafeCode(reporting.Code) => reporting.Code,
                JsonException => "report.request.invalid",
                _ => "reporting.unavailable",
            };
            if (!retryable || request.Attempts >= _maxAttempts)
            {
                if (TryReconcileAcceptedReport(request, now))
                {
                    return;
                }

                var failure = _store.FailReportOutboxDispatch(
                    request.OrganizationId,
                    request.OutboxId,
                    _leaseOwner,
                    errorCode,
                    retryable: false,
                    _maxAttempts,
                    now,
                    now);
                if (failure is not null && failure.Final)
                {
                    RecordReportFailure(request, errorCode, failure.Record.Attempts, now);
                }

                return;
            }

            var delaySeconds = _initialRetryDelay.TotalSeconds
                * Math.Pow(2, Math.Max(0, request.Attempts - 1));
            var nextAttempt = now + TimeSpan.FromSeconds(Math.Min(60, delaySeconds));
            var retryFailure = _store.FailReportOutboxDispatch(
                request.OrganizationId,
                request.OutboxId,
                _leaseOwner,
                errorCode,
                retryable: true,
                _maxAttempts,
                nextAttempt,
                now);
            if (retryFailure is not null && retryFailure.Final)
            {
                RecordReportFailure(
                    request, errorCode, retryFailure.Record.Attempts, now);
            }
        }
    }

    private bool TryReconcileAcceptedReport(
        ReportOutboxRecord request,
        DateTimeOffset now)
    {
        try
        {
            var existing = _reportTriggerService!.FindAcceptedTrigger(
                request.OrganizationId, request.RequestKey);
            if (existing is null)
            {
                return false;
            }

            CompleteReportDispatch(request, existing.Job.GenerationId, now);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void CompleteReportDispatch(
        ReportOutboxRecord request,
        string generationId,
        DateTimeOffset now)
    {
        var completed = _store.CompleteReportOutboxDispatch(
            request.OrganizationId,
            request.OutboxId,
            _leaseOwner,
            generationId,
            now);
        if (completed is null)
        {
            return;
        }

        var metadata = new Dictionary<string, object?>
        {
            ["outboxId"] = request.OutboxId,
            ["ruleId"] = request.RuleId,
            ["ruleRunId"] = request.RuleRunId,
            ["requestKey"] = request.RequestKey,
            ["generationId"] = generationId,
            ["attempts"] = completed.Attempts,
        };
        if (request.ProjectId is not null)
        {
            metadata["projectId"] = request.ProjectId;
        }

        _audit.RecordBestEffort(
            new OperationsAuditEvent(
                OperationsAuditEvents.ReportOutboxDispatched,
                request.OrganizationId,
                "dispatch",
                "report_outbox",
                request.OutboxId,
                metadata),
            "service",
            null,
            "report-outbox-dispatcher",
            $"outbox:{request.OutboxId}");
    }

    private void RecordReportFailure(
        ReportOutboxRecord request,
        string reasonCode,
        int attempts,
        DateTimeOffset now)
    {
        string? exceptionWorkItemId = null;
        try
        {
            var created = _store.CreateWorkItem(
                request.OrganizationId,
                new WorkItemCreateInput(
                    "exception",
                    $"Report dispatch {request.OutboxId} failed",
                    $"Report dispatch failed with code {reasonCode}.",
                    "normal",
                    null,
                    null,
                    null,
                    null,
                    null),
                new OperationsActor("service", "report-outbox-dispatcher"),
                now,
                writeBusinessEvent: false);
            exceptionWorkItemId = created.Current.WorkItemId;
        }
        catch (Exception)
        {
            // The failed outbox row and audit remain the durable failure state.
        }

        var metadata = new Dictionary<string, object?>
        {
            ["outboxId"] = request.OutboxId,
            ["ruleId"] = request.RuleId,
            ["ruleRunId"] = request.RuleRunId,
            ["requestKey"] = request.RequestKey,
            ["reasonCode"] = reasonCode,
            ["attempts"] = attempts,
            ["final"] = true,
        };
        if (request.ProjectId is not null)
        {
            metadata["projectId"] = request.ProjectId;
        }

        if (exceptionWorkItemId is not null)
        {
            metadata["exceptionWorkItemId"] = exceptionWorkItemId;
        }

        _audit.RecordBestEffort(
            new OperationsAuditEvent(
                OperationsAuditEvents.ReportOutboxFailed,
                request.OrganizationId,
                "dispatch",
                "report_outbox",
                request.OutboxId,
                metadata),
            "service",
            null,
            "report-outbox-dispatcher",
            $"outbox:{request.OutboxId}");
    }

    private static bool IsSafeCode(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 100
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':');

    private async Task DispatchOneAsync(
        OutboxRunRequestRecord request,
        CancellationToken cancellationToken)
    {
        HostRunStartOutcome outcome;
        try
        {
            var actor = new HostRunStartActor(
                request.ActorType,
                request.ActorId,
                request.ActorName,
                request.ActorUserId,
                request.ActorServiceIdentityId,
                request.ActorAgentId,
                ParseScopes(request.ActorScopesJson),
                request.OrganizationId);
            var command = new HostRunStartCommand(
                request.ProjectId,
                request.WorkflowId,
                request.WorkflowVersion,
                ParseInputs(request.InputsJson),
                request.Provider,
                request.Model,
                ParseConnections(request.ConnectionsJson),
                request.RequestKey);
            outcome = await _hostRunStarter
                .StartForActorAsync(
                    actor,
                    command,
                    $"outbox:{request.OutboxId}",
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Fail(
                request,
                "dispatch.cancelled",
                "The host stopped before the run request completed.",
                retryable: true,
                DateTimeOffset.UtcNow);
            throw;
        }
        catch (Exception)
        {
            Fail(
                request,
                "dispatch.error",
                "The run request could not be dispatched.",
                retryable: true,
                DateTimeOffset.UtcNow);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (outcome.Problem is null && outcome.Response is not null)
        {
            var completion = _store.CompleteOutboxDispatch(
                request.OrganizationId,
                request.OutboxId,
                _leaseOwner,
                outcome.Response.RunId,
                now);
            if (completion is null)
            {
                return;
            }

            try
            {
                _runLinkReconciler.ReconcileLinkedRun(
                    request.OrganizationId,
                    outcome.Response.RunId);
            }
            catch (Exception)
            {
                // The link is committed; the loop reconciliation pass retries
                // on the next tick.
            }

            var metadata = new Dictionary<string, object?>
            {
                ["outboxId"] = request.OutboxId,
                ["runId"] = outcome.Response.RunId,
                ["requestKey"] = request.RequestKey,
                ["workflowId"] = request.WorkflowId,
                ["workflowVersion"] = request.WorkflowVersion,
                ["sourceType"] = request.SourceType,
                ["sourceId"] = request.SourceId,
            };
            if (request.OperationId is not null)
            {
                metadata["operationId"] = request.OperationId;
            }

            if (request.WorkItemId is not null)
            {
                metadata["workItemId"] = request.WorkItemId;
            }

            _audit.RecordBestEffort(
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationRunDispatched,
                    request.OrganizationId,
                    "dispatch",
                    "outbox_run",
                    request.OutboxId,
                    metadata),
                request.ActorType,
                request.ActorUserId,
                request.ActorName,
                $"outbox:{request.OutboxId}");
            return;
        }

        var statusCode = (outcome.Problem as IStatusCodeHttpResult)?.StatusCode;
        var retryable = statusCode is null or >= 500 or 429;
        var (reasonCode, message) = statusCode switch
        {
            401 => ("dispatch.unauthorized", "The requesting actor is not authenticated."),
            403 => ("dispatch.forbidden", "The requesting actor is not permitted to start this run."),
            404 => ("dispatch.not_found", "The workflow or project was not found."),
            400 => ("dispatch.invalid", "The run request is invalid."),
            409 => ("dispatch.conflict", "The run request conflicts with the current project or request key state."),
            503 => ("dispatch.unavailable", "The host run service or audit store is unavailable."),
            _ => ("dispatch.failed", "The run request could not be dispatched."),
        };
        Fail(request, reasonCode, message, retryable, now);
    }

    private void Fail(
        OutboxRunRequestRecord request,
        string reasonCode,
        string message,
        bool retryable,
        DateTimeOffset now)
    {
        var delaySeconds = _initialRetryDelay.TotalSeconds
            * Math.Pow(2, Math.Max(0, request.Attempts - 1));
        var nextAttempt = now + TimeSpan.FromSeconds(Math.Min(60, delaySeconds));
        var failure = _store.FailOutboxDispatch(
            request.OrganizationId,
            request.OutboxId,
            _leaseOwner,
            message,
            retryable,
            _maxAttempts,
            nextAttempt,
            now);
        if (failure is null)
        {
            return;
        }

        var metadata = new Dictionary<string, object?>
        {
            ["outboxId"] = request.OutboxId,
            ["sourceType"] = request.SourceType,
            ["sourceId"] = request.SourceId,
            ["reasonCode"] = reasonCode,
            ["workflowId"] = request.WorkflowId,
            ["workflowVersion"] = request.WorkflowVersion,
            ["requestKey"] = request.RequestKey,
        };
        if (request.OperationId is not null)
        {
            metadata["operationId"] = request.OperationId;
        }

        if (request.WorkItemId is not null)
        {
            metadata["workItemId"] = request.WorkItemId;
        }

        _audit.RecordBestEffort(
            new OperationsAuditEvent(
                OperationsAuditEvents.OutboxDispatchFailed,
                request.OrganizationId,
                "dispatch",
                "outbox_run",
                request.OutboxId,
                metadata),
            "service",
            null,
            "run-outbox-dispatcher",
            $"outbox:{request.OutboxId}");
    }

    private static JsonElement ParseInputs(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }

    private static IReadOnlyDictionary<string, string>? ParseConnections(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string[] ParseScopes(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
