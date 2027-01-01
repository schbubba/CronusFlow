using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows;

/// <summary>One field in a declarative data model.</summary>
public sealed record WorkflowModelField(
    string Name,
    WorkflowFieldType Type,
    bool Required,
    string? Description,
    string? Reference,
    WorkflowArrayItem? Items,
    IReadOnlyDictionary<string, string> Constraints);
