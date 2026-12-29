using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Workforce;

namespace StoryForge.App.Workforce;

internal sealed record WorkforceBridgeItem(
    string EntityType,
    string EntityId,
    string OrganizationId,
    string SourceKind,
    string SourceId,
    string Action,
    string? Reason = null);

internal sealed record WorkforceBridgeResult(
    string Mode,
    string? RunId,
    string? TargetRunId,
    IReadOnlyList<WorkforceBridgeItem> Items,
    int Created,
    int Skipped,
    int Deleted,
    int Kept);

/// <summary>
/// Previewable, idempotent bridge from the security-owned organization members
/// and agents into workforce.db. It never changes security state: tokens,
/// roles, memberships and instructions stay untouched.
/// </summary>
internal sealed class WorkforceBridgeService
{
    private const string LegacyDefinitionKey = "legacy-security-agent";
    private const string LegacyDefinitionName = "Legacy security agent";
    private const string LegacyDefinitionVersion = "1.0.0";

    private readonly SecurityStore _security;
    private readonly IWorkforceMemberRepository _members;
    private readonly IWorkforceAgentRepository _agents;
    private readonly AuditTrail? _audit;
    private readonly TimeProvider _clock;

    public WorkforceBridgeService(
        SecurityStore security,
        IWorkforceMemberRepository members,
        IWorkforceAgentRepository agents,
        AuditTrail? audit = null,
        TimeProvider? clock = null)
    {
        _security = security ?? throw new ArgumentNullException(nameof(security));
        _members = members ?? throw new ArgumentNullException(nameof(members));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkforceBridgeResult> PreviewAsync(
        string? organizationId,
        string actorPrincipalId,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? selectedUserIds = null,
        IReadOnlyCollection<string>? selectedAgentIds = null)
    {
        var now = _clock.GetUtcNow();
        var plan = await BuildPlanAsync(
                organizationId,
                now,
                cancellationToken,
                selectedUserIds,
                selectedAgentIds)
            .ConfigureAwait(false);
        var items = plan.Select(ToPublicItem).ToArray();
        var created = items.Count(item => item.Action == "create");
        var skipped = items.Count(item => item.Action == "skip");
        var result = new WorkforceBridgeResult(
            "preview",
            null,
            null,
            items,
            created,
            skipped,
            0,
            0);
        RecordAudit("preview", actorPrincipalId, result, now, null);
        return result;
    }

    public async Task<WorkforceBridgeResult> ApplyAsync(
        string? organizationId,
        string actorPrincipalId,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? selectedUserIds = null,
        IReadOnlyCollection<string>? selectedAgentIds = null)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new WorkforceValidationException(
                "An organization identifier is required to apply the workforce bridge.");
        }

        var now = _clock.GetUtcNow();
        var runId = NewId("bridge_run_");
        var plan = await BuildPlanAsync(
                organizationId,
                now,
                cancellationToken,
                selectedUserIds,
                selectedAgentIds)
            .ConfigureAwait(false);
        await _members
            .AddBridgeRunAsync(
                new BridgeRunRecord(
                    runId,
                    organizationId,
                    "apply",
                    "completed",
                    actorPrincipalId,
                    now,
                    null,
                    "{}"),
                cancellationToken)
            .ConfigureAwait(false);
        var created = 0;
        var skipped = 0;
        var items = new List<WorkforceBridgeItem>();
        try
        {
            foreach (var item in plan)
            {
                if (item.Action == "skip")
                {
                    skipped++;
                    items.Add(ToPublicItem(item));
                    continue;
                }

                await CreateItemAsync(runId, item, now, cancellationToken)
                    .ConfigureAwait(false);
                created++;
                items.Add(ToPublicItem(item));
            }

            var result = new WorkforceBridgeResult(
                "apply",
                runId,
                null,
                items,
                created,
                skipped,
                0,
                0);
            await _members
                .UpdateBridgeRunAsync(
                    runId,
                    "completed",
                    _clock.GetUtcNow(),
                    SummaryJson(result),
                    cancellationToken)
                .ConfigureAwait(false);
            RecordAudit("apply", actorPrincipalId, result, now, runId);
            return result;
        }
        catch
        {
            await _members
                .UpdateBridgeRunAsync(
                    runId,
                    "failed",
                    _clock.GetUtcNow(),
                    "{}",
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
    }

    public async Task<WorkforceBridgeResult> RevertAsync(
        string? runId,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(runId))
        {
            throw new WorkforceValidationException(
                "A bridge run identifier is required for reversal.");
        }

        var target = await _members
            .GetBridgeRunAsync(runId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Bridge run '{runId}' was not found.",
                WorkforceErrorCodes.BridgeRunNotFound);
        if (target.Mode != "apply")
        {
            throw new WorkforceValidationException(
                "Only an applied bridge run can be reverted.");
        }

        var now = _clock.GetUtcNow();
        var revertRunId = NewId("bridge_run_");
        await _members
            .AddBridgeRunAsync(
                new BridgeRunRecord(
                    revertRunId,
                    target.OrganizationId,
                    "revert",
                    "completed",
                    actorPrincipalId,
                    now,
                    null,
                    "{}"),
                cancellationToken)
            .ConfigureAwait(false);
        var records = await _members
            .ListBridgeRecordsAsync(target.OrganizationId, runId, cancellationToken)
            .ConfigureAwait(false);
        var ordered = records
            .OrderBy(item => OrderOf(item.EntityType))
            .ThenBy(item => item.RecordId, StringComparer.Ordinal)
            .ToArray();
        var items = new List<WorkforceBridgeItem>(ordered.Length);
        var deleted = 0;
        var kept = 0;
        foreach (var record in ordered)
        {
            var removed = await _members
                .DeleteUnreferencedBridgedEntityAsync(
                    record.EntityType,
                    record.OrganizationId,
                    record.EntityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (removed)
            {
                await _members
                    .RemoveBridgeRecordAsync(record.RecordId, cancellationToken)
                    .ConfigureAwait(false);
                deleted++;
                items.Add(new WorkforceBridgeItem(
                    record.EntityType,
                    record.EntityId,
                    record.OrganizationId,
                    record.SourceKind,
                    record.SourceId,
                    "delete"));
            }
            else
            {
                kept++;
                items.Add(new WorkforceBridgeItem(
                    record.EntityType,
                    record.EntityId,
                    record.OrganizationId,
                    record.SourceKind,
                    record.SourceId,
                    "keep",
                    "referenced"));
            }
        }

        var result = new WorkforceBridgeResult(
            "revert",
            revertRunId,
            runId,
            items,
            0,
            0,
            deleted,
            kept);
        await _members
            .UpdateBridgeRunAsync(
                revertRunId,
                "completed",
                _clock.GetUtcNow(),
                SummaryJson(result),
                cancellationToken)
            .ConfigureAwait(false);
        RecordAudit("revert", actorPrincipalId, result, now, runId);
        return result;
    }

    private async Task<IReadOnlyList<BridgePlanItem>> BuildPlanAsync(
        string? organizationId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? selectedUserIds,
        IReadOnlyCollection<string>? selectedAgentIds)
    {
        var selective = selectedUserIds is not null || selectedAgentIds is not null;
        var organizations = _security.ListOrganizations()
            .Where(org => organizationId is null
                || string.Equals(org.OrganizationId, organizationId, StringComparison.Ordinal))
            .ToArray();
        if (organizationId is not null && organizations.Length == 0)
        {
            throw new WorkforceNotFoundException(
                $"Organization '{organizationId}' was not found.");
        }

        var plan = new List<BridgePlanItem>();
        foreach (var organization in organizations)
        {
            var orgId = organization.OrganizationId;
            var provenance = await _members
                .ListBridgeRecordsAsync(orgId, null, cancellationToken)
                .ConfigureAwait(false);
            var entities = provenance
                .Select(item => $"{item.EntityType}|{item.EntityId}")
                .ToHashSet(StringComparer.Ordinal);
            var sources = provenance
                .Select(item => $"{item.EntityType}|{item.SourceKind}|{item.SourceId}")
                .ToHashSet(StringComparer.Ordinal);
            var selectedUsers = selective && selectedUserIds is null
                ? []
                : _security.GetOrganizationMembers(orgId)
                    .Where(member => selectedUserIds is null
                        || selectedUserIds.Contains(member.UserId, StringComparer.Ordinal))
                    .ToArray();
            foreach (var member in selectedUsers)
            {
                var memberId = DeterministicId("member_", "security_user|" + orgId + "|" + member.UserId);
                var sourceId = DeterministicSourceId("security_user|" + orgId + "|" + member.UserId);
                var sourceKey = $"human_member|security_user|{sourceId}";
                var entityKey = $"human_member|{memberId}";
                if (sources.Contains(sourceKey) || entities.Contains(entityKey))
                {
                    plan.Add(BridgePlanItem.Skip(
                        "human_member",
                        memberId,
                        orgId,
                        "security_user",
                        sourceId,
                        "already_bridged"));
                    continue;
                }

                if (await _members
                        .HasActiveMemberForUserAsync(orgId, member.UserId, null, cancellationToken)
                        .ConfigureAwait(false))
                {
                    plan.Add(BridgePlanItem.Skip(
                        "human_member",
                        memberId,
                        orgId,
                        "security_user",
                        sourceId,
                        "existing_user_link"));
                    continue;
                }

                plan.Add(new BridgePlanItem
                {
                    Action = "create",
                    EntityType = "human_member",
                    EntityId = memberId,
                    OrganizationId = orgId,
                    SourceKind = "security_user",
                    SourceId = sourceId,
                    Member = new HumanMemberRecord(
                        memberId,
                        orgId,
                        member.UserId,
                        member.DisplayName,
                        null,
                        member.DisplayName,
                        WorkforceMemberStatuses.Active,
                        null,
                        null,
                        null,
                        now,
                        now,
                        1),
                });
            }

            var securityAgents = selective && selectedAgentIds is null
                ? []
                : _security.ListAgents(orgId)
                    .Where(agent => selectedAgentIds is null
                        || selectedAgentIds.Contains(agent.AgentId, StringComparer.Ordinal))
                    .ToArray();
            if (securityAgents.Length == 0)
            {
                continue;
            }

            var definition = await _agents
                .GetDefinitionByKeyAsync(
                    orgId,
                    LegacyDefinitionKey,
                    LegacyDefinitionVersion,
                    cancellationToken)
                .ConfigureAwait(false);
            var definitionSourceId = DeterministicSourceId(
                "agent_definition|" + orgId + "|" + LegacyDefinitionKey + "|" + LegacyDefinitionVersion);
            var definitionId = definition?.DefinitionId
                ?? DeterministicId(
                    "agentdef_",
                    "agent_definition|" + orgId + "|" + LegacyDefinitionKey + "|" + LegacyDefinitionVersion);
            if (definition is not null)
            {
                plan.Add(BridgePlanItem.Skip(
                    "agent_definition",
                    definitionId,
                    orgId,
                    "legacy_import",
                    definitionSourceId,
                    "existing_definition"));
            }
            else
            {
                var sourceKey = $"agent_definition|legacy_import|{definitionSourceId}";
                var entityKey = $"agent_definition|{definitionId}";
                if (sources.Contains(sourceKey) || entities.Contains(entityKey))
                {
                    plan.Add(BridgePlanItem.Skip(
                        "agent_definition",
                        definitionId,
                        orgId,
                        "legacy_import",
                        definitionSourceId,
                        "already_bridged"));
                }
                else
                {
                    plan.Add(new BridgePlanItem
                    {
                        Action = "create",
                        EntityType = "agent_definition",
                        EntityId = definitionId,
                        OrganizationId = orgId,
                        SourceKind = "legacy_import",
                        SourceId = definitionSourceId,
                        Definition = new AgentDefinitionRecord(
                            definitionId,
                            orgId,
                            LegacyDefinitionKey,
                            LegacyDefinitionName,
                            "Imported from existing organization agent records.",
                            LegacyDefinitionVersion,
                            AgentDefinitionStatuses.Published,
                            now,
                            now,
                            1),
                    });
                }
            }

            foreach (var agent in securityAgents)
            {
                var sourceId = DeterministicSourceId("security_agent|" + orgId + "|" + agent.AgentId);
                var sourceKey = $"workforce_agent|security_agent|{sourceId}";
                var entityKey = $"workforce_agent|{agent.AgentId}";
                var existing = await _agents
                    .GetAgentAsync(orgId, agent.AgentId, cancellationToken)
                    .ConfigureAwait(false);
                if (sources.Contains(sourceKey)
                    || entities.Contains(entityKey)
                    || existing is not null)
                {
                    plan.Add(BridgePlanItem.Skip(
                        "workforce_agent",
                        agent.AgentId,
                        orgId,
                        "security_agent",
                        sourceId,
                        existing is not null && !entities.Contains(entityKey)
                            ? "existing_agent_id"
                            : "already_bridged"));
                }
                else if (definition is not null
                    && definition.Status != AgentDefinitionStatuses.Published)
                {
                    plan.Add(BridgePlanItem.Skip(
                        "workforce_agent",
                        agent.AgentId,
                        orgId,
                        "security_agent",
                        sourceId,
                        "definition_not_published"));
                }
                else
                {
                    plan.Add(new BridgePlanItem
                    {
                        Action = "create",
                        EntityType = "workforce_agent",
                        EntityId = agent.AgentId,
                        OrganizationId = orgId,
                        SourceKind = "security_agent",
                        SourceId = sourceId,
                        Agent = new WorkforceAgentRecord(
                            agent.AgentId,
                            orgId,
                            definitionId,
                            agent.Name,
                            AgentLifecycles.Active,
                            Math.Max(1, agent.CurrentInstructionRevision),
                            AgentOperationalStatuses.Available,
                            null,
                            DateOnly.FromDateTime(agent.CreatedAt.UtcDateTime),
                            null,
                            null,
                            now,
                            now,
                            1),
                    });
                }

                var bindingSourceId = DeterministicSourceId(
                    "security_service_identity|" + orgId + "|" + agent.AgentId);
                var bindingSourceKey =
                    $"agent_service_binding|security_service_identity|{bindingSourceId}";
                var bindingId = DeterministicId(
                    "binding_",
                    "security_agent_binding|" + orgId + "|" + agent.AgentId);
                var bindingEntityKey = $"agent_service_binding|{bindingId}";
                if (sources.Contains(bindingSourceKey) || entities.Contains(bindingEntityKey))
                {
                    plan.Add(BridgePlanItem.Skip(
                        "agent_service_binding",
                        bindingId,
                        orgId,
                        "security_service_identity",
                        bindingSourceId,
                        "already_bridged"));
                }
                else if (existing?.Lifecycle == AgentLifecycles.Retired)
                {
                    plan.Add(BridgePlanItem.Skip(
                        "agent_service_binding",
                        bindingId,
                        orgId,
                        "security_service_identity",
                        bindingSourceId,
                        "agent_retired"));
                }
                else if (existing is null
                    && definition is not null
                    && definition.Status != AgentDefinitionStatuses.Published
                    && !sources.Contains(sourceKey)
                    && !entities.Contains(entityKey))
                {
                    plan.Add(BridgePlanItem.Skip(
                        "agent_service_binding",
                        bindingId,
                        orgId,
                        "security_service_identity",
                        bindingSourceId,
                        "agent_not_available"));
                }
                else
                {
                    var activeBindings = existing is null
                        ? []
                        : await _agents
                            .ListBindingsAsync(orgId, agent.AgentId, cancellationToken)
                            .ConfigureAwait(false);
                    if (activeBindings.Any(item =>
                            item.UnboundAt is null
                            && item.BindingRole == AgentBindingRoles.Execution))
                    {
                        var sameService = activeBindings.Any(item =>
                            item.UnboundAt is null
                            && item.ServiceIdentityId == agent.ServiceIdentityId);
                        plan.Add(BridgePlanItem.Skip(
                            "agent_service_binding",
                            bindingId,
                            orgId,
                            "security_service_identity",
                            bindingSourceId,
                            sameService ? "existing_binding" : "existing_active_binding"));
                    }
                    else
                    {
                        plan.Add(new BridgePlanItem
                        {
                            Action = "create",
                            EntityType = "agent_service_binding",
                            EntityId = bindingId,
                            OrganizationId = orgId,
                            SourceKind = "security_service_identity",
                            SourceId = bindingSourceId,
                            Binding = new AgentServiceBindingRecord(
                                bindingId,
                                orgId,
                                agent.AgentId,
                                agent.ServiceIdentityId,
                                AgentBindingRoles.Execution,
                                now,
                                null,
                                "workforce-bridge"),
                        });
                    }
                }
            }
        }

        if (selective && plan.Count == 0)
        {
            throw new WorkforceNotFoundException(
                "No selected security users or agents were found in the selected organizations.");
        }

        return plan;
    }

    private async Task CreateItemAsync(
        string runId,
        BridgePlanItem item,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        switch (item.EntityType)
        {
            case "agent_definition":
                await _agents
                    .CreateDefinitionAsync(item.Definition!, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "human_member":
                await _members
                    .CreateMemberAsync(item.Member!, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "workforce_agent":
                await _agents
                    .CreateAgentAsync(item.Agent!, null, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "agent_service_binding":
                await _agents
                    .BindServiceIdentityAsync(item.Binding!, now, cancellationToken)
                    .ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported bridge entity type '{item.EntityType}'.");
        }

        await _members
            .AddBridgeRecordAsync(
                new BridgeProvenanceRecord(
                    NewId("bridge_rec_"),
                    runId,
                    item.OrganizationId,
                    item.EntityType,
                    item.EntityId,
                    item.SourceKind,
                    item.SourceId,
                    now),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private void RecordAudit(
        string mode,
        string actorPrincipalId,
        WorkforceBridgeResult result,
        DateTimeOffset occurredAt,
        string? targetRunId)
    {
        if (_audit is null)
        {
            return;
        }

        var actor = new AuditActorRef("human", actorPrincipalId, actorPrincipalId);
        var metadata = JsonSerializer.SerializeToElement(
            new
            {
                mode,
                runId = result.RunId,
                targetRunId,
                result.Created,
                result.Skipped,
                result.Deleted,
                result.Kept,
            },
            AuditContract.Json);
        _audit.Record(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "workforce.bridge." + mode,
            "administration",
            occurredAt,
            "success",
            "info",
            actor,
            null,
            new AuditTargetRef("workforce_bridge", result.RunId ?? targetRunId),
            mode,
            null,
            metadata,
            new AuditSourceRef(AuditService.HostProducer)));
    }

    private static WorkforceBridgeItem ToPublicItem(BridgePlanItem item) =>
        new(
            item.EntityType,
            item.EntityId,
            item.OrganizationId,
            item.SourceKind,
            item.SourceId,
            item.Action,
            item.Reason);

    private static string SummaryJson(WorkforceBridgeResult result) =>
        JsonSerializer.Serialize(
            new
            {
                result.Created,
                result.Skipped,
                result.Deleted,
                result.Kept,
                result.TargetRunId,
            },
            AuditContract.Json);

    private static int OrderOf(string entityType) => entityType switch
    {
        "agent_service_binding" => 0,
        "workforce_agent" => 1,
        "agent_definition" => 2,
        "human_member" => 3,
        _ => 4,
    };

    private static string NewId(string prefix) =>
        prefix + Guid.NewGuid().ToString("N");

    private static string DeterministicId(string prefix, string seed) =>
        prefix + Hash(seed)[..24];

    private static string DeterministicSourceId(string seed) =>
        Hash(seed)[..48];

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    private sealed class BridgePlanItem
    {
        public string Action { get; init; } = "create";
        public string EntityType { get; init; } = string.Empty;
        public string EntityId { get; init; } = string.Empty;
        public string OrganizationId { get; init; } = string.Empty;
        public string SourceKind { get; init; } = string.Empty;
        public string SourceId { get; init; } = string.Empty;
        public string? Reason { get; init; }
        public HumanMemberRecord? Member { get; init; }
        public AgentDefinitionRecord? Definition { get; init; }
        public WorkforceAgentRecord? Agent { get; init; }
        public AgentServiceBindingRecord? Binding { get; init; }

        public static BridgePlanItem Skip(
            string entityType,
            string entityId,
            string organizationId,
            string sourceKind,
            string sourceId,
            string reason) =>
            new()
            {
                Action = "skip",
                EntityType = entityType,
                EntityId = entityId,
                OrganizationId = organizationId,
                SourceKind = sourceKind,
                SourceId = sourceId,
                Reason = reason,
            };
    }
}
