using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    private static readonly IReadOnlyDictionary<string, HashSet<string>> LinkRelations =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["project"] = new(["project_context"], StringComparer.Ordinal),
            ["run"] = new(["assigned_run", "evidence", "produced_by", "depends_on"], StringComparer.Ordinal),
            ["artifact"] = new(["evidence", "fulfills", "artifact_of", "produced_by"], StringComparer.Ordinal),
            ["work_item"] = new(["tracks", "evidence", "depends_on", "follow_up", "related"], StringComparer.Ordinal),
            ["operation"] = new(["depends_on", "blocks", "follow_up", "related"], StringComparer.Ordinal),
        };

    public OperationLinkMutationResult? CreateOperationLink(
        string organizationId,
        string operationId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now,
        int? targetVersion = null) =>
        CreateLink(
            organizationId,
            "operation",
            operationId,
            operationId,
            relation,
            targetType,
            targetId,
            targetVersion,
            createdByUserId,
            actor,
            now);

    public OperationLinkMutationResult? CreateWorkItemLink(
        string organizationId,
        string workItemId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now,
        int? targetVersion = null) =>
        CreateLink(
            organizationId,
            "work_item",
            workItemId,
            null,
            relation,
            targetType,
            targetId,
            targetVersion,
            createdByUserId,
            actor,
            now);

    private OperationLinkMutationResult? CreateLink(
        string organizationId,
        string sourceType,
        string sourceId,
        string? owningOperationId,
        string relation,
        string targetType,
        string targetId,
        int? targetVersion,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(sourceId, sourceType == "operation" ? "operationId" : "workItemId");
        var (cleanTargetType, cleanTargetId, cleanRelation) =
            NormalizeOperationLinkInput(relation, targetType, targetId);
        var cleanVersion = NormalizeLinkTargetVersion(cleanTargetType, targetVersion);
        var cleanCreator = OptionalIdentifier(createdByUserId, "createdByUserId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (owningOperationId is not null
                && ReadOperationRow(context, organizationId, owningOperationId) is null)
            {
                return null;
            }

            if (owningOperationId is null)
            {
                var workItem = context.WorkItems.AsNoTracking().SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.WorkItemId == sourceId);
                if (workItem is null)
                {
                    return null;
                }

                owningOperationId = workItem.OperationId;
            }

            var duplicate = context.OperationLinks.AsNoTracking().Any(item =>
                item.OrganizationId == organizationId
                && item.SourceType == sourceType
                && item.SourceId == sourceId
                && item.TargetType == cleanTargetType
                && item.TargetId == cleanTargetId
                && item.Relation == cleanRelation
                && (item.TargetVersion ?? 0) == (cleanVersion ?? 0));
            if (duplicate)
            {
                throw new OperationsConflictException("This operation link already exists.");
            }

            var linkId = OperationsIds.NewLink();
            context.OperationLinks.Add(new OperationLinkEntity
            {
                OrganizationId = organizationId,
                LinkId = linkId,
                OperationId = owningOperationId,
                SourceType = sourceType,
                SourceId = sourceId,
                TargetType = cleanTargetType,
                TargetId = cleanTargetId,
                TargetVersion = cleanVersion,
                Relation = cleanRelation,
                CreatedByUserId = cleanCreator,
                CreatedAt = Timestamp(now),
            });
            string? timelineId = null;
            var metadata = new Dictionary<string, object?>
            {
                ["linkId"] = linkId,
                ["sourceType"] = sourceType,
                ["sourceId"] = sourceId,
                ["targetType"] = cleanTargetType,
                ["targetId"] = cleanTargetId,
                ["relation"] = cleanRelation,
            };
            if (cleanVersion is not null)
            {
                metadata["targetVersion"] = cleanVersion;
            }

            if (owningOperationId is not null || sourceType == "work_item")
            {
                timelineId = InsertTimeline(
                    context,
                    organizationId,
                    owningOperationId,
                    sourceType == "work_item" ? "work_item" : "link",
                    sourceType == "work_item" ? sourceId : linkId,
                    "operation.link.created",
                    actor,
                    "operation.link.created",
                    metadata,
                    now,
                    businessSubjectType: sourceType,
                    businessSubjectId: sourceId);
            }

            context.SaveChanges();
            transaction.Commit();
            return new OperationLinkMutationResult(
                new OperationLinkRecord(
                    organizationId,
                    linkId,
                    owningOperationId,
                    sourceType,
                    sourceId,
                    cleanTargetType,
                    cleanTargetId,
                    cleanRelation,
                    cleanCreator,
                    now,
                    cleanVersion),
                timelineId);
        }
    }

    public IReadOnlyList<OperationLinkRecord> ListOperationLinks(
        string organizationId,
        string operationId) =>
        ListLinks(organizationId, "operation", operationId, "operationId");

    public IReadOnlyList<OperationLinkRecord> ListWorkItemLinks(
        string organizationId,
        string workItemId) =>
        ListLinks(organizationId, "work_item", workItemId, "workItemId");

    public IReadOnlyList<OperationLinkRecord> ListWorkItemArtifactLinks(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var workItem = context.WorkItems.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.WorkItemId == workItemId);
            var owningOperationId = workItem?.OperationId;
            return context.OperationLinks.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.TargetType == "artifact"
                    && ((item.SourceType == "work_item" && item.SourceId == workItemId)
                        || (item.SourceType == "operation"
                            && owningOperationId != null
                            && item.OperationId == owningOperationId)))
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.LinkId)
                .ToList()
                .Select(ReadLink)
                .ToArray();
        }
    }

    public IReadOnlyList<OperationLinkRecord> ListOperationArtifactLinks(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.OperationLinks.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.OperationId == operationId
                    && item.TargetType == "artifact")
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.LinkId)
                .ToList()
                .Select(ReadLink)
                .ToArray();
        }
    }

    private IReadOnlyList<OperationLinkRecord> ListLinks(
        string organizationId,
        string sourceType,
        string sourceId,
        string parameterName)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(sourceId, parameterName);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.OperationLinks.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.SourceType == sourceType
                    && item.SourceId == sourceId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.LinkId)
                .ToList()
                .Select(ReadLink)
                .ToArray();
        }
    }

    public OperationLinkRemovalResult? RemoveOperationLink(
        string organizationId,
        string operationId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now) =>
        RemoveLink(organizationId, "operation", operationId, linkId, reasonCode, actor, now);

    public OperationLinkRemovalResult? RemoveWorkItemLink(
        string organizationId,
        string workItemId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now) =>
        RemoveLink(organizationId, "work_item", workItemId, linkId, reasonCode, actor, now);

    private OperationLinkRemovalResult? RemoveLink(
        string organizationId,
        string sourceType,
        string sourceId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(sourceId, sourceType == "operation" ? "operationId" : "workItemId");
        RequireIdentifier(linkId, "linkId");
        var reason = OperationsDefinitionValidator.OptionalSafeToken(reasonCode, "reasonCode");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.OperationLinks.SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.SourceType == sourceType
                && item.SourceId == sourceId
                && item.LinkId == linkId);
            if (entity is null)
            {
                return null;
            }

            var link = ReadLink(entity);
            context.OperationLinks.Remove(entity);
            var metadata = new Dictionary<string, object?>
            {
                ["sourceType"] = link.SourceType,
                ["sourceId"] = link.SourceId,
                ["targetType"] = link.TargetType,
                ["targetId"] = link.TargetId,
                ["relation"] = link.Relation,
            };
            if (link.TargetVersion is not null)
            {
                metadata["targetVersion"] = link.TargetVersion;
            }

            if (reason is not null)
            {
                metadata["reasonCode"] = reason;
            }

            string? timelineId = null;
            if (link.OperationId is not null || link.SourceType == "work_item")
            {
                timelineId = InsertTimeline(
                    context,
                    organizationId,
                    link.OperationId,
                    link.SourceType == "work_item" ? "work_item" : "link",
                    link.SourceType == "work_item" ? link.SourceId : linkId,
                    "operation.link.removed",
                    actor,
                    "operation.link.removed",
                    metadata,
                    now,
                    businessSubjectType: link.SourceType,
                    businessSubjectId: link.SourceId);
            }

            context.SaveChanges();
            transaction.Commit();
            return new OperationLinkRemovalResult(link, timelineId);
        }
    }

    public void RestoreOperationLink(OperationLinkRecord previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = CreateContext(previous.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            context.OperationLinks.Add(new OperationLinkEntity
            {
                OrganizationId = previous.OrganizationId,
                LinkId = previous.LinkId,
                OperationId = previous.OperationId,
                SourceType = previous.SourceType,
                SourceId = previous.SourceId,
                TargetType = previous.TargetType,
                TargetId = previous.TargetId,
                TargetVersion = previous.TargetVersion,
                Relation = previous.Relation,
                CreatedByUserId = previous.CreatedByUserId,
                CreatedAt = Timestamp(previous.CreatedAt),
            });
            if (timelineId is not null)
            {
                DeleteTimeline(context, previous.OrganizationId, timelineId);
            }

            context.SaveChanges();
            transaction.Commit();
        }
    }

    public void DeleteCreatedOperationLink(string organizationId, string linkId, string? timelineId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(linkId, "linkId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            context.OperationLinks
                .Where(item => item.OrganizationId == organizationId && item.LinkId == linkId)
                .ExecuteDelete();
            if (timelineId is not null)
            {
                DeleteTimeline(context, organizationId, timelineId);
                context.SaveChanges();
            }

            transaction.Commit();
        }
    }

    private static OperationLinkRecord ReadLink(OperationLinkEntity entity) =>
        new(
            entity.OrganizationId,
            entity.LinkId,
            entity.OperationId,
            entity.SourceType,
            entity.SourceId,
            entity.TargetType,
            entity.TargetId,
            entity.Relation,
            entity.CreatedByUserId,
            ParseTimestamp(entity.CreatedAt),
            entity.TargetVersion);

    public static (string TargetType, string TargetId, string Relation) NormalizeOperationLinkInput(
        string? relation,
        string? targetType,
        string? targetId)
    {
        var cleanTargetType = targetType?.Trim() ?? string.Empty;
        if (!LinkRelations.ContainsKey(cleanTargetType))
        {
            throw new OperationsValidationException(
                "targetType must be project, run, artifact, work_item or operation.");
        }

        var cleanRelation = RequireLinkRelation(relation, cleanTargetType);
        var cleanTargetId = targetId?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanTargetId, 200))
        {
            throw new OperationsValidationException("targetId must be a safe identifier.");
        }

        return (cleanTargetType, cleanTargetId, cleanRelation);
    }

    public static int? NormalizeLinkTargetVersion(string? targetType, int? targetVersion)
    {
        var cleanTarget = targetType?.Trim() ?? string.Empty;
        if (targetVersion is not null && targetVersion <= 0)
        {
            throw new OperationsValidationException("targetVersion must be a positive integer.");
        }

        if (cleanTarget == "artifact" && targetVersion is null)
        {
            throw new OperationsValidationException("targetVersion is required for artifact links.");
        }

        if (targetVersion is not null && cleanTarget is not "artifact" and not "work_item")
        {
            throw new OperationsValidationException(
                "targetVersion is only supported for artifact and work_item links.");
        }

        return targetVersion;
    }

    private static string RequireLinkRelation(string? relation, string? targetType)
    {
        var cleanRelation = relation?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanRelation, 64))
        {
            throw new OperationsValidationException("relation is required and must be a safe identifier.");
        }

        var cleanTarget = targetType?.Trim() ?? string.Empty;
        if (!LinkRelations.TryGetValue(cleanTarget, out var allowed))
        {
            throw new OperationsValidationException(
                "targetType must be project, run, artifact, work_item or operation.");
        }

        if (!allowed.Contains(cleanRelation))
        {
            throw new OperationsValidationException(
                $"relation '{cleanRelation}' is not supported for {cleanTarget} links.");
        }

        return cleanRelation;
    }
}
