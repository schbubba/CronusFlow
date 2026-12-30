using Microsoft.Extensions.DependencyInjection;
using StoryForge.Organization;

namespace StoryForge.App.Security;

internal sealed record OrganizationDriftEntry(
    string OrganizationId,
    string Kind,
    IReadOnlyList<string> Fields);

internal sealed record OrganizationVerificationReport(
    bool Valid,
    int SecurityCount,
    int RegistryCount,
    int MatchedCount,
    IReadOnlyList<OrganizationDriftEntry> Drifts,
    int PendingSyncCount,
    IReadOnlyList<string> PendingOutboxIds,
    IReadOnlyList<OrganizationSyncOutboxMessage> PendingOutbox,
    string? Failure);

/// <summary>
/// Read-only reconciliation of the security store organization projections
/// against the organization registry and synchronization outbox.
/// </summary>
internal sealed class OrganizationReconciliation
{
    private readonly IServiceScopeFactory _scopeFactory;

    public OrganizationReconciliation(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<OrganizationVerificationReport> VerifyAsync(
        IReadOnlyList<OrganizationSecurityProjection> securityOrganizations,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(securityOrganizations);
        IReadOnlyList<StoryForge.Organization.OrganizationRecord> registry;
        IReadOnlyList<OrganizationSyncOutboxMessage> pending;
        int pendingCount;
        using (var scope = _scopeFactory.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            registry = await administration
                .ListForReconciliationAsync(cancellationToken)
                .ConfigureAwait(false);
            pending = await administration
                .ListPendingSyncAsync(OrganizationLimits.MaxListLimit, cancellationToken)
                .ConfigureAwait(false);
            pendingCount = await administration
                .CountPendingSyncAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        var registryById = registry.ToDictionary(
            item => item.OrganizationId,
            StringComparer.Ordinal);
        var securityById = new Dictionary<string, OrganizationSecurityProjection>(StringComparer.Ordinal);
        foreach (var projection in securityOrganizations)
        {
            securityById[projection.OrganizationId] = projection;
        }

        var drifts = new List<OrganizationDriftEntry>();
        var matched = 0;
        foreach (var projection in securityById.Values.OrderBy(item => item.OrganizationId, StringComparer.Ordinal))
        {
            if (!registryById.TryGetValue(projection.OrganizationId, out var record))
            {
                drifts.Add(new OrganizationDriftEntry(
                    projection.OrganizationId,
                    "missing_in_registry",
                    []));
                continue;
            }

            var fields = new List<string>();
            if (!string.Equals(record.DisplayName, projection.DisplayName, StringComparison.Ordinal))
            {
                fields.Add("displayName");
            }

            if (!string.Equals(record.Description, projection.Description, StringComparison.Ordinal))
            {
                fields.Add("description");
            }

            if (!string.Equals(record.Status, projection.Status, StringComparison.Ordinal))
            {
                fields.Add("status");
            }

            if (record.CreatedAt != projection.CreatedAt)
            {
                fields.Add("createdAt");
            }

            if (fields.Count > 0)
            {
                drifts.Add(new OrganizationDriftEntry(
                    projection.OrganizationId,
                    "field_mismatch",
                    fields));
            }
            else
            {
                matched++;
            }
        }

        foreach (var record in registryById.Values.OrderBy(item => item.OrganizationId, StringComparer.Ordinal))
        {
            if (securityById.ContainsKey(record.OrganizationId))
            {
                continue;
            }

            drifts.Add(new OrganizationDriftEntry(
                record.OrganizationId,
                "extra_in_registry",
                []));
        }

        var pendingIds = pending.Select(item => item.OutboxId).ToArray();
        var valid = drifts.Count == 0 && pendingCount == 0;
        return new OrganizationVerificationReport(
            valid,
            securityById.Count,
            registryById.Count,
            matched,
            drifts,
            pendingCount,
            pendingIds,
            pending,
            valid ? null : "Organization registry drift or pending synchronization was found.");
    }
}
