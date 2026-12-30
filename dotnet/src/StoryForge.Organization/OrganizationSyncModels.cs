namespace StoryForge.Organization;

/// <summary>Direction of a security/organization registry synchronization event.</summary>
public static class OrganizationSyncDirections
{
    public const string SecurityToOrganization = "security_to_organization";
    public const string OrganizationToSecurity = "organization_to_security";

    public static readonly IReadOnlyList<string> All =
    [
        SecurityToOrganization,
        OrganizationToSecurity,
    ];

    public static bool IsValid(string? value) =>
        value is SecurityToOrganization or OrganizationToSecurity;
}

/// <summary>Event kinds carried by the organization synchronization outbox.</summary>
public static class OrganizationSyncEventTypes
{
    public const string Profile = "profile";
    public const string Status = "status";
    public const string Deleted = "deleted";

    public static bool IsValidFor(string? direction, string? eventType) =>
        direction switch
        {
            OrganizationSyncDirections.SecurityToOrganization =>
                eventType is Profile or Status or Deleted,
            OrganizationSyncDirections.OrganizationToSecurity =>
                eventType is Profile,
            _ => false,
        };
}

/// <summary>
/// Security-owned organization projection used for the idempotent parity copy
/// and reconciliation. Ownership and parent links are deliberately absent.
/// </summary>
public sealed record OrganizationSecurityProjection(
    string OrganizationId,
    string DisplayName,
    string? Description,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record OrganizationBackfillResult(
    int Created,
    int Updated,
    int Unchanged,
    int Deleted);

public sealed record OrganizationSyncOutboxMessage(
    string OutboxId,
    string OrganizationId,
    string Direction,
    string EventType,
    int Attempts,
    string? LastError,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

/// <summary>Bounded retention policy for processed organization sync outbox rows.</summary>
public static class OrganizationSyncRetention
{
    public static readonly TimeSpan ProcessedRetention = TimeSpan.FromDays(7);
    public static readonly TimeSpan PruneInterval = TimeSpan.FromDays(1);
    public const int PruneBatchLimit = 500;
}
