using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed class BridgeRunEntity : IOrganizationScopedEntity
{
    public string RunId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ActorPrincipalId { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string SummaryJson { get; set; } = "{}";
}

internal sealed class BridgeRecordEntity : IOrganizationScopedEntity
{
    public string RecordId { get; set; } = string.Empty;
    public string RunId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string SourceKind { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class PositionEntity : IOrganizationScopedEntity
{
    public string PositionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string UnitId { get; set; } = string.Empty;
    public string JobDefinitionId { get; set; } = string.Empty;
    public string JobVersionId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? TitleOverride { get; set; }
    public string? LevelOverride { get; set; }
    public int Headcount { get; set; }
    public string? EngagementTypesAllowed { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string? SupersedesPositionId { get; set; }
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class PositionResponsibilityEntity : IOrganizationScopedEntity
{
    public string PositionResponsibilityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string PositionId { get; set; } = string.Empty;
    public string ResponsibilityId { get; set; } = string.Empty;
    public int? Weight { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class PositionReportingRelationshipEntity : IOrganizationScopedEntity
{
    public string PositionReportingId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string PositionId { get; set; } = string.Empty;
    public string ReportsToPositionId { get; set; } = string.Empty;
    public string RelationshipType { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class PositionAssignmentEntity : IOrganizationScopedEntity
{
    public string AssignmentId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string PositionId { get; set; } = string.Empty;
    public string HolderKind { get; set; } = string.Empty;
    public string? HumanMemberId { get; set; }
    public string? AgentId { get; set; }
    public string AssignmentType { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string AssignedByPrincipalId { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class MemberReportingLineEntity : IOrganizationScopedEntity
{
    public string ReportingLineId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string ReportsKind { get; set; } = string.Empty;
    public string? ReportsHumanMemberId { get; set; }
    public string? ReportsAgentId { get; set; }
    public string ManagerKind { get; set; } = string.Empty;
    public string? ManagerHumanMemberId { get; set; }
    public string? ManagerAgentId { get; set; }
    public string? ManagerPositionId { get; set; }
    public string RelationshipType { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}
