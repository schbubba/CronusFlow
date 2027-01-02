using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed partial class WorkforceRepository :
    IWorkforceMemberRepository,
    IWorkforceAgentRepository,
    IWorkforceJobRepository
{
    private readonly WorkforceDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public WorkforceRepository(
        WorkforceDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context;
        _trustedScopes =
            trustedScopes ?? WorkforceModuleDatabase.CreateHostTrustedScopeSource();
    }

    // ---- Members ---------------------------------------------------------

    public async Task<HumanMemberRecord> CreateMemberAsync(
        HumanMemberRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new HumanMemberEntity
        {
            MemberId = record.MemberId,
            OrganizationId = record.OrganizationId,
            UserId = record.UserId,
            GivenName = record.GivenName,
            FamilyName = record.FamilyName,
            DisplayName = record.DisplayName,
            Status = record.Status,
            PrimaryEngagementType = record.PrimaryEngagementType,
            EmploymentStartDate = record.EmploymentStartDate,
            EmploymentEndDate = record.EmploymentEndDate,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Members.Add(entity);
        await SaveAsync(
                cancellationToken,
                "A member with this identifier or active user link already exists.",
                WorkforceErrorCodes.ActiveUserLinkExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<HumanMemberRecord?> UpdateMemberAsync(
        HumanMemberRecord record,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = await _context.Members
            .SingleOrDefaultAsync(
                item => item.MemberId == record.MemberId
                    && item.OrganizationId == record.OrganizationId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "member");
        entity.UserId = record.UserId;
        entity.GivenName = record.GivenName;
        entity.FamilyName = record.FamilyName;
        entity.DisplayName = record.DisplayName;
        entity.Status = record.Status;
        entity.PrimaryEngagementType = record.PrimaryEngagementType;
        entity.EmploymentStartDate = record.EmploymentStartDate;
        entity.EmploymentEndDate = record.EmploymentEndDate;
        entity.UpdatedAt = record.UpdatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(
                cancellationToken,
                "Another active member is already linked to this user.",
                WorkforceErrorCodes.ActiveUserLinkExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<HumanMemberRecord?> EndMemberAsync(
        HumanMemberRecord record,
        DateOnly endDate,
        string? reason,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = await _context.Members
            .SingleOrDefaultAsync(
                item => item.MemberId == record.MemberId
                    && item.OrganizationId == record.OrganizationId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "member");
        if (entity.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "The member is already ended.",
                WorkforceErrorCodes.MemberEnded);
        }

        var engagements = await _context.Engagements
            .Where(item => item.OrganizationId == record.OrganizationId
                && item.MemberId == record.MemberId
                && (item.Status == EngagementStatuses.Active
                    || item.Status == EngagementStatuses.Future))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        foreach (var engagement in engagements)
        {
            if (engagement.StartDate > endDate)
            {
                engagement.Status = EngagementStatuses.Cancelled;
                engagement.EndDate = null;
            }
            else
            {
                engagement.Status = EngagementStatuses.Ended;
                engagement.EndDate = endDate;
            }

            engagement.ReasonForEnding = reason;
            engagement.UpdatedAt = updatedAt;
            engagement.RowVersion = checked(engagement.RowVersion + 1);
        }

        entity.UserId = record.UserId;
        entity.GivenName = record.GivenName;
        entity.FamilyName = record.FamilyName;
        entity.DisplayName = record.DisplayName;
        entity.Status = record.Status;
        entity.PrimaryEngagementType = record.PrimaryEngagementType;
        entity.EmploymentStartDate = record.EmploymentStartDate;
        entity.EmploymentEndDate = record.EmploymentEndDate;
        entity.UpdatedAt = record.UpdatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<HumanMemberRecord?> GetMemberAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Members
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.MemberId == memberId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<HumanMemberRecord>> ListMembersAsync(
        string organizationId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.Members
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeEnded)
        {
            query = query.Where(item => item.Status != WorkforceMemberStatuses.Ended);
        }

        return await query
            .OrderBy(item => item.DisplayName)
            .ThenBy(item => item.MemberId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasActiveMemberForUserAsync(
        string organizationId,
        string userId,
        string? excludeMemberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Members
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId
                    && item.UserId == userId
                    && item.Status != WorkforceMemberStatuses.Ended
                    && (excludeMemberId == null || item.MemberId != excludeMemberId),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<MemberEngagementRecord> CreateEngagementAsync(
        MemberEngagementRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new MemberEngagementEntity
        {
            EngagementId = record.EngagementId,
            OrganizationId = record.OrganizationId,
            MemberId = record.MemberId,
            EngagementType = record.EngagementType,
            Status = record.Status,
            StartDate = record.StartDate,
            EndDate = record.EndDate,
            JobTitleText = record.JobTitleText,
            ReasonForEnding = record.ReasonForEnding,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Engagements.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The engagement already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<MemberEngagementRecord?> EndEngagementAsync(
        string organizationId,
        string engagementId,
        DateOnly endDate,
        string? reasonForEnding,
        int expectedRowVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Engagements
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.EngagementId == engagementId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "engagement");
        entity.Status = EngagementStatuses.Ended;
        entity.EndDate = endDate;
        entity.ReasonForEnding = reasonForEnding;
        entity.UpdatedAt = now;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<MemberEngagementRecord?> GetEngagementAsync(
        string organizationId,
        string engagementId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Engagements
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.EngagementId == engagementId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<MemberEngagementRecord>> ListEngagementsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Engagements
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.MemberId == memberId)
            .OrderByDescending(item => item.StartDate)
            .ThenBy(item => item.EngagementId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasOverlappingEngagementAsync(
        string organizationId,
        string memberId,
        DateOnly startDate,
        DateOnly? endDate,
        string? excludeEngagementId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var existing = await _context.Engagements
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.MemberId == memberId
                && item.Status != EngagementStatuses.Cancelled
                && (excludeEngagementId == null || item.EngagementId != excludeEngagementId))
            .Select(item => new { item.StartDate, item.EndDate })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return existing.Any(item =>
            item.StartDate <= (endDate ?? DateOnly.MaxValue)
            && startDate <= (item.EndDate ?? DateOnly.MaxValue));
    }

    public async Task<MemberContactPointRecord> AddContactPointAsync(
        MemberContactPointRecord record,
        bool clearOtherPrimaries,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        if (clearOtherPrimaries)
        {
            var others = await _context.ContactPoints
                .Where(item => item.OrganizationId == record.OrganizationId
                    && item.MemberId == record.MemberId
                    && item.Kind == record.Kind
                    && item.IsPrimary)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var other in others)
            {
                other.IsPrimary = false;
                other.UpdatedAt = record.CreatedAt;
            }
        }

        var entity = new MemberContactPointEntity
        {
            ContactPointId = record.ContactPointId,
            OrganizationId = record.OrganizationId,
            MemberId = record.MemberId,
            Kind = record.Kind,
            Value = record.Value,
            IsPrimary = record.IsPrimary,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
        };
        _context.ContactPoints.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The contact point already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<MemberContactPointRecord>> ListContactPointsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.ContactPoints
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.MemberId == memberId)
            .OrderByDescending(item => item.IsPrimary)
            .ThenBy(item => item.CreatedAt)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    // ---- Bridge ----------------------------------------------------------

    public async Task AddBridgeRunAsync(
        BridgeRunRecord run,
        CancellationToken cancellationToken)
    {
        UseOrg(run.OrganizationId);
        _context.BridgeRuns.Add(new BridgeRunEntity
        {
            RunId = run.RunId,
            OrganizationId = run.OrganizationId,
            Mode = run.Mode,
            Status = run.Status,
            ActorPrincipalId = run.ActorPrincipalId,
            StartedAt = run.StartedAt,
            CompletedAt = run.CompletedAt,
            SummaryJson = run.SummaryJson,
        });
        await SaveAsync(
                cancellationToken,
                "A bridge run with this identifier already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
    }

    public async Task UpdateBridgeRunAsync(
        string runId,
        string status,
        DateTimeOffset completedAt,
        string summaryJson,
        CancellationToken cancellationToken)
    {
        var entity = await _context.BridgeRuns
            .SingleOrDefaultAsync(item => item.RunId == runId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        UseOrg(entity.OrganizationId);
        entity.Status = status;
        entity.CompletedAt = completedAt;
        entity.SummaryJson = summaryJson;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<BridgeRunRecord?> GetBridgeRunAsync(
        string runId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.BridgeRuns
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.RunId == runId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<BridgeProvenanceRecord>> ListBridgeRecordsAsync(
        string organizationId,
        string? runId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.BridgeRecords
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (runId is not null)
        {
            query = query.Where(item => item.RunId == runId);
        }

        return await query
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.RecordId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task AddBridgeRecordAsync(
        BridgeProvenanceRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        _context.BridgeRecords.Add(new BridgeRecordEntity
        {
            RecordId = record.RecordId,
            RunId = record.RunId,
            OrganizationId = record.OrganizationId,
            EntityType = record.EntityType,
            EntityId = record.EntityId,
            SourceKind = record.SourceKind,
            SourceId = record.SourceId,
            CreatedAt = record.CreatedAt,
        });
        await SaveAsync(
                cancellationToken,
                "The bridge provenance record already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
    }

    public async Task RemoveBridgeRecordAsync(
        string recordId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.BridgeRecords
            .SingleOrDefaultAsync(item => item.RecordId == recordId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        _context.BridgeRecords.Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteUnreferencedBridgedEntityAsync(
        string entityType,
        string organizationId,
        string entityId,
        CancellationToken cancellationToken)
    {
        if (entityType == "human_member")
        {
            UseOrg(organizationId);
            var referenced = await _context.Engagements
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.MemberId == entityId,
                    cancellationToken)
                .ConfigureAwait(false)
                || await _context.ContactPoints
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.MemberId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.PositionAssignments
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.HumanMemberId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.MemberReportingLines
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && (item.ReportsHumanMemberId == entityId
                                || item.ManagerHumanMemberId == entityId),
                        cancellationToken)
                    .ConfigureAwait(false);
            if (referenced)
            {
                return false;
            }

            var member = await _context.Members
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.MemberId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (member is null)
            {
                return true;
            }

            _context.Members.Remove(member);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (entityType == "agent_service_binding")
        {
            UseOrg(organizationId);
            var binding = await _context.Bindings
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.BindingId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (binding is null)
            {
                return true;
            }

            _context.Bindings.Remove(binding);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (entityType == "workforce_agent")
        {
            UseOrg(organizationId);
            var agent = await _context.Agents
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.AgentId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (agent is null)
            {
                return true;
            }

            var referenced = await _context.Capabilities
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.AgentId == entityId,
                    cancellationToken)
                .ConfigureAwait(false)
                || await _context.Bindings
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                .ConfigureAwait(false)
                || await _context.Assignments
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                .ConfigureAwait(false)
                || await _context.LifecycleEvents
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.PositionAssignments
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.AgentId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.MemberReportingLines
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && (item.ReportsAgentId == entityId
                                || item.ManagerAgentId == entityId),
                        cancellationToken)
                    .ConfigureAwait(false)
                || await _context.Agents
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.OrganizationId == organizationId
                            && item.SupersededByAgentId == entityId,
                        cancellationToken)
                    .ConfigureAwait(false);
            if (referenced)
            {
                return false;
            }

            _context.Agents.Remove(agent);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (entityType == "agent_definition")
        {
            UseOrg(organizationId);
            var definition = await _context.AgentDefinitions
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.DefinitionId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (definition is null)
            {
                return true;
            }

            var referenced = await _context.Agents
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.DefinitionId == entityId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (referenced)
            {
                return false;
            }

            _context.AgentDefinitions.Remove(definition);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    public async Task<int> PurgeAllDataAsync(CancellationToken cancellationToken)
    {
        _context.UseScope(_trustedScopes.CreateScope("workforce-purge"));
        await _context.MemberReportingLines.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.PositionAssignments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.PositionReporting.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.PositionResponsibilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Positions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.BridgeRecords.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.BridgeRuns.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.JobDuties.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.JobVersions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.JobDefinitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Assignments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.LifecycleEvents.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Bindings.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Capabilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Agents.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.AgentDefinitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.ContactPoints.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await _context.Engagements.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return await _context.Members.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

}
