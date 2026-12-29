namespace StoryForge.Operations;

/// <summary>Pure validation and normalization rules for operational links.</summary>
public static class OperationsLinkRules
{
    private static readonly IReadOnlyDictionary<string, HashSet<string>> LinkRelations =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["project"] = new(["project_context"], StringComparer.Ordinal),
            ["run"] = new(
                ["assigned_run", "evidence", "produced_by", "depends_on"],
                StringComparer.Ordinal),
            ["artifact"] = new(
                ["evidence", "fulfills", "artifact_of", "produced_by"],
                StringComparer.Ordinal),
            ["work_item"] = new(
                ["tracks", "evidence", "depends_on", "follow_up", "related"],
                StringComparer.Ordinal),
            ["operation"] = new(
                ["depends_on", "blocks", "follow_up", "related"],
                StringComparer.Ordinal),
        };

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
            throw new OperationsValidationException(
                "targetVersion must be a positive integer.");
        }

        if (cleanTarget == "artifact" && targetVersion is null)
        {
            throw new OperationsValidationException(
                "targetVersion is required for artifact links.");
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
