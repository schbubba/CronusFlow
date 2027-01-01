using System.Text.Json.Nodes;

namespace CronusFlow.Core.Workflows;

/// <summary>
/// One host-owned workflow step attempt. The host resolves authority, scope and
/// inputs before calling a registered handler; the Python runtime never runs
/// host-only steps.
/// </summary>
public sealed record HostWorkflowStepContext(
    string RunId,
    string WorkflowId,
    string WorkflowVersion,
    string StepId,
    int Attempt,
    string? OrganizationId,
    string? ProjectId,
    string? InitiatedByUserId,
    string? ExecutingServiceIdentityId,
    string? ExecutingAgentId,
    DateTimeOffset StartedAt,
    string TraceId);

/// <summary>The safe result of one host-owned workflow step attempt.</summary>
public sealed record HostWorkflowStepResult(
    bool Succeeded,
    IReadOnlyDictionary<string, JsonNode?> Outputs,
    IReadOnlyList<string> Diagnostics,
    string? ErrorCode = null)
{
    public static HostWorkflowStepResult Success(
        IReadOnlyDictionary<string, JsonNode?> outputs,
        IReadOnlyList<string>? diagnostics = null) =>
        new(true, outputs, diagnostics ?? []);

    public static HostWorkflowStepResult Failure(
        string errorCode,
        string diagnostic) =>
        new(false, new Dictionary<string, JsonNode?>(StringComparer.Ordinal), [diagnostic], errorCode);
}

/// <summary>Executes one host-only workflow step type before any runtime call.</summary>
public interface IHostWorkflowStepHandler
{
    string TypeId { get; }

    string TypeVersion { get; }

    Task<HostWorkflowStepResult> ExecuteAsync(
        HostWorkflowStepContext context,
        IReadOnlyDictionary<string, string> configuration,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        CancellationToken cancellationToken = default);
}

/// <summary>The shared registry of host-only workflow step handlers.</summary>
public interface IHostWorkflowStepRegistry
{
    bool TryGet(
        string typeId,
        string typeVersion,
        out IHostWorkflowStepHandler handler);
}

/// <summary>
/// Default registry injected once into the workflow run service. Host-only
/// steps are matched by exact type id and version; unregistered steps continue
/// to the Python runtime.
/// </summary>
public sealed class HostWorkflowStepRegistry : IHostWorkflowStepRegistry
{
    private readonly Dictionary<string, IHostWorkflowStepHandler> _handlers =
        new(StringComparer.Ordinal);

    public HostWorkflowStepRegistry(IEnumerable<IHostWorkflowStepHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        foreach (var handler in handlers)
        {
            ArgumentNullException.ThrowIfNull(handler);
            if (string.IsNullOrWhiteSpace(handler.TypeId)
                || string.IsNullOrWhiteSpace(handler.TypeVersion))
            {
                throw new ArgumentException(
                    "A host workflow step handler needs a type id and version.",
                    nameof(handlers));
            }

            var key = handler.TypeId + "@" + handler.TypeVersion;
            if (!_handlers.TryAdd(key, handler))
            {
                throw new ArgumentException(
                    $"Host workflow step handler '{key}' is registered more than once.",
                    nameof(handlers));
            }
        }
    }

    public bool TryGet(
        string typeId,
        string typeVersion,
        out IHostWorkflowStepHandler handler) =>
        _handlers.TryGetValue(typeId + "@" + typeVersion, out handler!);
}
