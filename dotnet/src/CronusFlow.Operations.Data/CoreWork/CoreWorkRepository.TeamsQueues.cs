using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository
{
    public IReadOnlyList<TeamRecord> ListTeams(
        string organizationId,
        string? status = null,
        int limit = 100,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        var cleanStatus = NormalizeOptionalDirectoryStatus(status);
        RequirePage(limit, offset);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.Teams.Where(item => item.OrganizationId == organizationId);
            if (cleanStatus is not null)
            {
                query = query.Where(item => item.Status == cleanStatus);
            }

            var rows = query
                .OrderBy(item => item.Name.ToLower())
                .ThenBy(item => item.TeamId)
                .Skip(offset)
                .Take(limit)
                .AsNoTracking()
                .ToList();
            return rows.Select(row => ReadTeam(context, row)).ToArray();
        }
    }

    public TeamRecord? GetTeam(string organizationId, string teamId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var row = context.Teams.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.TeamId == teamId);
            return row is null ? null : ReadTeam(context, row);
        }
    }

    public TeamChangeResult CreateTeam(
        string organizationId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var cleanName = RequireDirectoryName(name, "team");
        var cleanDescription = OptionalText(description, 2000, "description");
        var members = NormalizeMemberIds(memberUserIds);
        var teamId = OperationsIds.NewTeam();
        lock (_gate)
        {
            using var context = Open(organizationId);
            context.Teams.Add(new TeamEntity
            {
                TeamId = teamId,
                OrganizationId = organizationId,
                Name = cleanName,
                Description = cleanDescription,
                Status = DirectoryStates.Active,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            InsertDirectoryMembers(context, organizationId, teamId, true, members, now);
            SaveChanges(context);
            var current = ReadTeamRecord(context, organizationId, teamId);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                null,
                "team",
                teamId,
                "team.created",
                actor,
                "team.created",
                new Dictionary<string, object?>
                {
                    ["status"] = current.Status,
                    ["memberCount"] = current.MemberUserIds.Count,
                },
                now);
            SaveChanges(context);
            return new TeamChangeResult(current, current, [], timelineId, true);
        }
    }

    public TeamChangeResult? UpdateTeam(
        string organizationId,
        string teamId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        bool membersSpecified,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var entity = context.Teams.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TeamId == teamId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadTeam(context, entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            EnsureDirectoryActive(current.Status, "team");
            var changedFields = new List<string>();
            var cleanName = current.Name;
            if (name is not null)
            {
                var value = RequireDirectoryName(name, "team");
                if (!string.Equals(value, cleanName, StringComparison.Ordinal))
                {
                    cleanName = value;
                    changedFields.Add("name");
                }
            }

            var cleanDescription = current.Description;
            if (description is not null)
            {
                var value = OptionalText(description, 2000, "description");
                if (!string.Equals(value, cleanDescription, StringComparison.Ordinal))
                {
                    cleanDescription = value;
                    changedFields.Add("description");
                }
            }

            var members = current.MemberUserIds;
            if (membersSpecified)
            {
                var value = NormalizeMemberIds(memberUserIds);
                if (!value.SequenceEqual(members, StringComparer.Ordinal))
                {
                    members = value;
                    changedFields.Add("memberUserIds");
                }
            }

            if (changedFields.Count == 0)
            {
                return new TeamChangeResult(current, current, [], null, false);
            }

            entity.Name = cleanName;
            entity.Description = cleanDescription;
            entity.UpdatedAt = Timestamp(now);
            if (membersSpecified)
            {
                ReplaceDirectoryMembers(context, organizationId, teamId, true, members, now);
            }

            SaveChanges(context);
            var updated = ReadTeamRecord(context, organizationId, teamId);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                null,
                "team",
                teamId,
                "team.updated",
                actor,
                "team.updated",
                new Dictionary<string, object?> { ["changedFields"] = changedFields },
                now);
            SaveChanges(context);
            return new TeamChangeResult(current, updated, changedFields, timelineId, true);
        }
    }

    public TeamChangeResult? DisableTeam(
        string organizationId,
        string teamId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var entity = context.Teams.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TeamId == teamId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadTeam(context, entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (string.Equals(current.Status, DirectoryStates.Disabled, StringComparison.Ordinal))
            {
                return new TeamChangeResult(current, current, [], null, false);
            }

            entity.Status = DirectoryStates.Disabled;
            entity.UpdatedAt = Timestamp(now);
            entity.DisabledAt = Timestamp(now);
            var updated = current with
            {
                Status = DirectoryStates.Disabled,
                UpdatedAt = now,
                DisabledAt = now,
            };
            var timelineId = InsertTimeline(
                context,
                organizationId,
                null,
                "team",
                teamId,
                "team.disabled",
                actor,
                "team.disabled",
                new Dictionary<string, object?>
                {
                    ["priorStatus"] = DirectoryStates.Active,
                    ["status"] = DirectoryStates.Disabled,
                },
                now);
            SaveChanges(context);
            return new TeamChangeResult(current, updated, ["status"], timelineId, true);
        }
    }

    public void RestoreTeam(TeamRecord previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = Open(previous.OrganizationId);
            var entity = context.Teams.SingleOrDefault(
                item => item.OrganizationId == previous.OrganizationId && item.TeamId == previous.TeamId);
            if (entity is not null)
            {
                entity.Name = previous.Name;
                entity.Description = previous.Description;
                entity.Status = previous.Status;
                entity.UpdatedAt = Timestamp(previous.UpdatedAt);
                entity.DisabledAt = Timestamp(previous.DisabledAt);
            }

            ReplaceDirectoryMembers(
                context,
                previous.OrganizationId,
                previous.TeamId,
                true,
                previous.MemberUserIds,
                previous.CreatedAt);
            if (timelineId is not null)
            {
                DeleteTimeline(context, previous.OrganizationId, timelineId);
            }

            SaveChanges(context);
        }
    }

    public void DeleteTeamForRollback(string organizationId, string teamId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            DeleteDirectoryRollback(context, organizationId, teamId, true);
            SaveChanges(context);
        }
    }

    public IReadOnlyList<QueueRecord> ListQueues(
        string organizationId,
        string? status = null,
        int limit = 100,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        var cleanStatus = NormalizeOptionalDirectoryStatus(status);
        RequirePage(limit, offset);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.Queues.Where(item => item.OrganizationId == organizationId);
            if (cleanStatus is not null)
            {
                query = query.Where(item => item.Status == cleanStatus);
            }

            var rows = query
                .OrderBy(item => item.Name.ToLower())
                .ThenBy(item => item.QueueId)
                .Skip(offset)
                .Take(limit)
                .AsNoTracking()
                .ToList();
            return rows.Select(row => ReadQueue(context, row)).ToArray();
        }
    }

    public QueueRecord? GetQueue(string organizationId, string queueId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var row = context.Queues.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.QueueId == queueId);
            return row is null ? null : ReadQueue(context, row);
        }
    }

    public QueueChangeResult CreateQueue(
        string organizationId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var cleanName = RequireDirectoryName(name, "queue");
        var cleanDescription = OptionalText(description, 2000, "description");
        var members = NormalizeMemberIds(memberUserIds);
        var queueId = OperationsIds.NewQueue();
        lock (_gate)
        {
            using var context = Open(organizationId);
            context.Queues.Add(new QueueEntity
            {
                QueueId = queueId,
                OrganizationId = organizationId,
                Name = cleanName,
                Description = cleanDescription,
                Status = DirectoryStates.Active,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            InsertDirectoryMembers(context, organizationId, queueId, false, members, now);
            SaveChanges(context);
            var current = ReadQueueRecord(context, organizationId, queueId);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                null,
                "queue",
                queueId,
                "queue.created",
                actor,
                "queue.created",
                new Dictionary<string, object?>
                {
                    ["status"] = current.Status,
                    ["memberCount"] = current.MemberUserIds.Count,
                },
                now);
            SaveChanges(context);
            return new QueueChangeResult(current, current, [], timelineId, true);
        }
    }

    public QueueChangeResult? UpdateQueue(
        string organizationId,
        string queueId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        bool membersSpecified,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var entity = context.Queues.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.QueueId == queueId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadQueue(context, entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            EnsureDirectoryActive(current.Status, "queue");
            var changedFields = new List<string>();
            var cleanName = current.Name;
            if (name is not null)
            {
                var value = RequireDirectoryName(name, "queue");
                if (!string.Equals(value, cleanName, StringComparison.Ordinal))
                {
                    cleanName = value;
                    changedFields.Add("name");
                }
            }

            var cleanDescription = current.Description;
            if (description is not null)
            {
                var value = OptionalText(description, 2000, "description");
                if (!string.Equals(value, cleanDescription, StringComparison.Ordinal))
                {
                    cleanDescription = value;
                    changedFields.Add("description");
                }
            }

            var members = current.MemberUserIds;
            if (membersSpecified)
            {
                var value = NormalizeMemberIds(memberUserIds);
                if (!value.SequenceEqual(members, StringComparer.Ordinal))
                {
                    members = value;
                    changedFields.Add("memberUserIds");
                }
            }

            if (changedFields.Count == 0)
            {
                return new QueueChangeResult(current, current, [], null, false);
            }

            entity.Name = cleanName;
            entity.Description = cleanDescription;
            entity.UpdatedAt = Timestamp(now);
            if (membersSpecified)
            {
                ReplaceDirectoryMembers(context, organizationId, queueId, false, members, now);
            }

            SaveChanges(context);
            var updated = ReadQueueRecord(context, organizationId, queueId);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                null,
                "queue",
                queueId,
                "queue.updated",
                actor,
                "queue.updated",
                new Dictionary<string, object?> { ["changedFields"] = changedFields },
                now);
            SaveChanges(context);
            return new QueueChangeResult(current, updated, changedFields, timelineId, true);
        }
    }

    public QueueChangeResult? DisableQueue(
        string organizationId,
        string queueId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var entity = context.Queues.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.QueueId == queueId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadQueue(context, entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (string.Equals(current.Status, DirectoryStates.Disabled, StringComparison.Ordinal))
            {
                return new QueueChangeResult(current, current, [], null, false);
            }

            entity.Status = DirectoryStates.Disabled;
            entity.UpdatedAt = Timestamp(now);
            entity.DisabledAt = Timestamp(now);
            var updated = current with
            {
                Status = DirectoryStates.Disabled,
                UpdatedAt = now,
                DisabledAt = now,
            };
            var timelineId = InsertTimeline(
                context,
                organizationId,
                null,
                "queue",
                queueId,
                "queue.disabled",
                actor,
                "queue.disabled",
                new Dictionary<string, object?>
                {
                    ["priorStatus"] = DirectoryStates.Active,
                    ["status"] = DirectoryStates.Disabled,
                },
                now);
            SaveChanges(context);
            return new QueueChangeResult(current, updated, ["status"], timelineId, true);
        }
    }

    public void RestoreQueue(QueueRecord previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = Open(previous.OrganizationId);
            var entity = context.Queues.SingleOrDefault(
                item => item.OrganizationId == previous.OrganizationId && item.QueueId == previous.QueueId);
            if (entity is not null)
            {
                entity.Name = previous.Name;
                entity.Description = previous.Description;
                entity.Status = previous.Status;
                entity.UpdatedAt = Timestamp(previous.UpdatedAt);
                entity.DisabledAt = Timestamp(previous.DisabledAt);
            }

            ReplaceDirectoryMembers(
                context,
                previous.OrganizationId,
                previous.QueueId,
                false,
                previous.MemberUserIds,
                previous.CreatedAt);
            if (timelineId is not null)
            {
                DeleteTimeline(context, previous.OrganizationId, timelineId);
            }

            SaveChanges(context);
        }
    }

    public void DeleteQueueForRollback(string organizationId, string queueId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            DeleteDirectoryRollback(context, organizationId, queueId, false);
            SaveChanges(context);
        }
    }

    private static TeamRecord ReadTeam(OperationsDbContext context, TeamEntity row) =>
        new(
            row.TeamId!,
            row.OrganizationId,
            row.Name,
            row.Description,
            row.Status,
            context.TeamMembers.AsNoTracking()
                .Where(item => item.OrganizationId == row.OrganizationId && item.TeamId == row.TeamId)
                .OrderBy(item => item.UserId)
                .Select(item => item.UserId)
                .ToArray(),
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            ParseNullableTimestamp(row.DisabledAt));

    private static TeamRecord ReadTeamRecord(OperationsDbContext context, string organizationId, string teamId)
    {
        var row = context.Teams.AsNoTracking()
            .Single(item => item.OrganizationId == organizationId && item.TeamId == teamId);
        return ReadTeam(context, row);
    }

    private static QueueRecord ReadQueue(OperationsDbContext context, QueueEntity row) =>
        new(
            row.QueueId!,
            row.OrganizationId,
            row.Name,
            row.Description,
            row.Status,
            context.QueueMembers.AsNoTracking()
                .Where(item => item.OrganizationId == row.OrganizationId && item.QueueId == row.QueueId)
                .OrderBy(item => item.UserId)
                .Select(item => item.UserId)
                .ToArray(),
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            ParseNullableTimestamp(row.DisabledAt));

    private static QueueRecord ReadQueueRecord(OperationsDbContext context, string organizationId, string queueId)
    {
        var row = context.Queues.AsNoTracking()
            .Single(item => item.OrganizationId == organizationId && item.QueueId == queueId);
        return ReadQueue(context, row);
    }

    private static void InsertDirectoryMembers(
        OperationsDbContext context,
        string organizationId,
        string directoryId,
        bool isTeam,
        IReadOnlyList<string> members,
        DateTimeOffset now)
    {
        foreach (var userId in members)
        {
            if (isTeam)
            {
                if (!context.TeamMembers.Local.Any(item => item.OrganizationId == organizationId
                        && item.TeamId == directoryId && item.UserId == userId))
                {
                    context.TeamMembers.Add(new TeamMemberEntity
                    {
                        OrganizationId = organizationId,
                        TeamId = directoryId,
                        UserId = userId,
                        CreatedAt = Timestamp(now),
                    });
                }
            }
            else if (!context.QueueMembers.Local.Any(item => item.OrganizationId == organizationId
                    && item.QueueId == directoryId && item.UserId == userId))
            {
                context.QueueMembers.Add(new QueueMemberEntity
                {
                    OrganizationId = organizationId,
                    QueueId = directoryId,
                    UserId = userId,
                    CreatedAt = Timestamp(now),
                });
            }
        }
    }

    private static void ReplaceDirectoryMembers(
        OperationsDbContext context,
        string organizationId,
        string directoryId,
        bool isTeam,
        IReadOnlyList<string> members,
        DateTimeOffset now)
    {
        if (isTeam)
        {
            context.TeamMembers.RemoveRange(context.TeamMembers.Where(
                item => item.OrganizationId == organizationId && item.TeamId == directoryId));
        }
        else
        {
            context.QueueMembers.RemoveRange(context.QueueMembers.Where(
                item => item.OrganizationId == organizationId && item.QueueId == directoryId));
        }

        InsertDirectoryMembers(context, organizationId, directoryId, isTeam, members, now);
    }

    private static void DeleteDirectoryRollback(
        OperationsDbContext context,
        string organizationId,
        string directoryId,
        bool isTeam)
    {
        if (isTeam)
        {
            context.TeamMembers.RemoveRange(context.TeamMembers.Where(
                item => item.OrganizationId == organizationId && item.TeamId == directoryId));
            var team = context.Teams.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TeamId == directoryId);
            if (team is not null)
            {
                context.Teams.Remove(team);
            }
        }
        else
        {
            context.QueueMembers.RemoveRange(context.QueueMembers.Where(
                item => item.OrganizationId == organizationId && item.QueueId == directoryId));
            var queue = context.Queues.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.QueueId == directoryId);
            if (queue is not null)
            {
                context.Queues.Remove(queue);
            }
        }

        context.OperationTimelines.RemoveRange(context.OperationTimelines.Where(
            item => item.OrganizationId == organizationId
                && item.EntityId == directoryId
                && (item.EntityType == "team" || item.EntityType == "queue")));
    }

    private static string? NormalizeOptionalDirectoryStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        var normalized = status.Trim().ToLowerInvariant();
        if (!DirectoryStates.IsValid(normalized))
        {
            throw new OperationsValidationException("status must be active or disabled.");
        }

        return normalized;
    }

    private static string RequireDirectoryName(string? value, string kind)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 200 || name.Contains('\0'))
        {
            throw new OperationsValidationException(
                $"{kind} name is required and must be at most 200 characters.");
        }

        return name;
    }

    private static IReadOnlyList<string> NormalizeMemberIds(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        if (values.Count > 200)
        {
            throw new OperationsValidationException("memberUserIds has too many entries.");
        }

        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var clean = value?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(clean, 128))
            {
                throw new OperationsValidationException(
                    "memberUserIds must contain safe user identifiers.");
            }

            result.Add(clean);
        }

        return result.ToArray();
    }

    private static void EnsureDirectoryActive(string status, string kind)
    {
        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException($"The {kind} is disabled.");
        }
    }
}
