using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{

    private static bool JsonChanged<T>(T before, T after) =>
            !string.Equals(
                JsonSerializer.Serialize(before, OrganizationTemplateRules.JsonOptions),
                JsonSerializer.Serialize(after, OrganizationTemplateRules.JsonOptions),
                StringComparison.Ordinal);

    private async Task<Dictionary<string, string>> ApplyWorkforceAsync(
        string organizationId,
        string actor,
        OrganizationTemplateVersionRecord toVersion,
        DateOnly today,
        OrganizationTemplateContent fromContent,
        OrganizationTemplateContent toContent,
        Dictionary<string, string> unitIds,
        List<TemplateCreatedRecord> created,
        CancellationToken cancellationToken)
    {
        var fromJobsByKey = fromContent.Jobs.ToDictionary(
            item => item.ElementKey,
            StringComparer.Ordinal);
        var fromPositionsByKey = fromContent.Positions.ToDictionary(
            item => item.ElementKey,
            StringComparer.Ordinal);
        var addedJobs = toContent.Jobs
            .Where(item => !fromJobsByKey.ContainsKey(item.ElementKey))
            .ToArray();
        var changedJobs = toContent.Jobs
            .Where(item => fromJobsByKey.TryGetValue(item.ElementKey, out var previous)
                && JsonChanged(previous, item))
            .ToArray();
        var addedPositions = toContent.Positions
            .Where(item => !fromPositionsByKey.ContainsKey(item.ElementKey))
            .ToArray();
        var changedPositions = toContent.Positions
            .Where(item => fromPositionsByKey.TryGetValue(item.ElementKey, out var previous)
                && JsonChanged(previous, item))
            .ToArray();
        var changedJobElementKeys = changedJobs
            .Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        var jobResults = new Dictionary<string, TemplateJobProvisionResult>(
            StringComparer.Ordinal);
        var positionIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var closedPositionIds = new HashSet<string>(StringComparer.Ordinal);
        var hasWorkforceChanges = addedJobs.Length > 0
            || changedJobs.Length > 0
            || addedPositions.Length > 0
            || changedPositions.Length > 0;
        if (hasWorkforceChanges || _workforce is not null)
        {
            var target = _workforce;
            if (hasWorkforceChanges && target is null)
            {
                throw new OrganizationConflictException(
                    "A workforce target is required to apply job or position changes.",
                    OrganizationTemplateErrorCodes.InstantiationConflict);
            }

            if (target is not null)
            {
                var provisioned = await target
                    .ListProvisionedAsync(organizationId, null, cancellationToken)
                    .ConfigureAwait(false);
                var provisionedForTarget = await target
                    .ListProvisionedAsync(
                        organizationId,
                        toVersion.TemplateVersionId,
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (var item in provisioned)
                {
                    if (item.Kind == "job_definition" && item.RelatedRecordId is not null)
                    {
                        jobResults[item.ElementKey] = new TemplateJobProvisionResult(
                            item.ElementKey,
                            item.RecordId,
                            item.RelatedRecordId);
                    }
                    else if (item.Kind == "position")
                    {
                        positionIds[item.ElementKey] = item.RecordId;
                    }
                    else if (item.Kind == "position_closed")
                    {
                        closedPositionIds.Add(item.RecordId);
                    }
                }

                if (hasWorkforceChanges)
                {
                    foreach (var job in addedJobs)
                    {
                        if (jobResults.ContainsKey(job.ElementKey))
                        {
                            continue;
                        }

                        var result = await target
                            .CreateJobAsync(
                                organizationId,
                                toVersion.TemplateVersionId,
                                new TemplateJobProvisionRequest(
                                    job.ElementKey,
                                    job.ElementKey,
                                    job.Title,
                                    job.Level,
                                    job.Summary,
                                    job.Qualifications,
                                    job.Duties
                                        .OrderBy(item => item.SortOrder)
                                        .Select(item => item.Description)
                                        .ToArray(),
                                    today),
                                actor,
                                cancellationToken)
                            .ConfigureAwait(false);
                        jobResults[job.ElementKey] = result;
                        created.Add(new TemplateCreatedRecord(
                            "job_definition",
                            job.ElementKey,
                            result.JobDefinitionId));
                        created.Add(new TemplateCreatedRecord(
                            "job_version",
                            job.ElementKey,
                            result.JobVersionId));
                    }

                    foreach (var job in changedJobs)
                    {
                        if (!jobResults.TryGetValue(job.ElementKey, out var existingJob))
                        {
                            throw new OrganizationConflictException(
                                $"Job definition '{job.ElementKey}' was not found for template update.",
                                OrganizationTemplateErrorCodes.InstantiationConflict);
                        }

                        var alreadyVersioned = provisionedForTarget
                            .FirstOrDefault(item => item.Kind == "job_definition"
                                && item.ElementKey == job.ElementKey
                                && item.RelatedRecordId is not null);
                        if (alreadyVersioned is not null)
                        {
                            jobResults[job.ElementKey] = new TemplateJobProvisionResult(
                                job.ElementKey,
                                alreadyVersioned.RecordId,
                                alreadyVersioned.RelatedRecordId!);
                            continue;
                        }

                        var result = await target
                            .CreateJobVersionAsync(
                                organizationId,
                                toVersion.TemplateVersionId,
                                existingJob.JobDefinitionId,
                                new TemplateJobProvisionRequest(
                                    job.ElementKey,
                                    job.ElementKey,
                                    job.Title,
                                    job.Level,
                                    job.Summary,
                                    job.Qualifications,
                                    job.Duties
                                        .OrderBy(item => item.SortOrder)
                                        .Select(item => item.Description)
                                        .ToArray(),
                                    today),
                                actor,
                                cancellationToken)
                            .ConfigureAwait(false);
                        jobResults[job.ElementKey] = result;
                        created.Add(new TemplateCreatedRecord(
                            "job_version",
                            job.ElementKey,
                            result.JobVersionId));
                        created.Add(new TemplateCreatedRecord(
                            "job_updated",
                            job.ElementKey,
                            result.JobDefinitionId));
                    }

                    foreach (var position in OrderPositions(toContent.Positions))
                    {
                        var isAdded = !fromPositionsByKey.ContainsKey(position.ElementKey);
                        var isChanged = !isAdded
                            && JsonChanged(fromPositionsByKey[position.ElementKey], position);
                        var jobChanged = changedJobElementKeys.Contains(position.JobElementKey);
                        if (!isAdded && !isChanged && !jobChanged)
                        {
                            continue;
                        }

                        if (!jobResults.TryGetValue(position.JobElementKey, out var jobResult))
                        {
                            throw new OrganizationConflictException(
                                $"Job definition '{position.JobElementKey}' was not found for position '{position.ElementKey}'.",
                                OrganizationTemplateErrorCodes.InstantiationConflict);
                        }

                        var needsUpdate = isChanged || jobChanged;
                        var alreadyAppliedPosition = provisionedForTarget
                            .FirstOrDefault(item => item.Kind == "position"
                                && item.ElementKey == position.ElementKey);
                        if (isAdded && positionIds.ContainsKey(position.ElementKey))
                        {
                            // A resumed apply already created this position before failing later.
                        }
                        else if (needsUpdate && alreadyAppliedPosition is not null)
                        {
                            positionIds[position.ElementKey] = alreadyAppliedPosition.RecordId;
                        }
                        else if (needsUpdate
                            && positionIds.TryGetValue(position.ElementKey, out var existingPositionId))
                        {
                            var result = await target
                                .UpdatePositionAsync(
                                    organizationId,
                                    toVersion.TemplateVersionId,
                                    position.ElementKey,
                                    existingPositionId,
                                    unitIds[position.UnitElementKey],
                                    jobResult.JobDefinitionId,
                                    jobResult.JobVersionId,
                                    position.TitleOverride,
                                    position.Headcount,
                                    today,
                                    actor,
                                    cancellationToken)
                                .ConfigureAwait(false);
                            closedPositionIds.Add(existingPositionId);
                            positionIds[position.ElementKey] = result.PositionId;
                            created.Add(new TemplateCreatedRecord(
                                "position_updated",
                                position.ElementKey,
                                result.PositionId));
                        }
                        else
                        {
                            var result = await target
                                .CreatePositionAsync(
                                    organizationId,
                                    toVersion.TemplateVersionId,
                                    new TemplatePositionProvisionRequest(
                                        position.ElementKey,
                                        position.ElementKey,
                                        position.TitleOverride,
                                        position.Headcount,
                                        unitIds[position.UnitElementKey],
                                        jobResult.JobDefinitionId,
                                        jobResult.JobVersionId,
                                        today),
                                    actor,
                                    cancellationToken)
                                .ConfigureAwait(false);
                            positionIds[position.ElementKey] = result.PositionId;
                            created.Add(new TemplateCreatedRecord(
                                "position",
                                position.ElementKey,
                                result.PositionId));
                        }

                    }

                    foreach (var position in OrderPositions(toContent.Positions))
                    {
                        if (position.ReportsToElementKey is null
                            || !positionIds.TryGetValue(position.ElementKey, out var positionId)
                            || !positionIds.TryGetValue(
                                position.ReportsToElementKey,
                                out var reportsToPositionId))
                        {
                            continue;
                        }

                        await target
                            .AddPositionReportingAsync(
                                organizationId,
                                positionId,
                                reportsToPositionId,
                                "administrative",
                                today,
                                actor,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                }

                var activePositionAssignments = await _governance
                    .ListResponsibilityAssignmentsAsync(
                        organizationId,
                        ResponsibilityTargetKinds.Position,
                        null,
                        false,
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (var oldAssignment in activePositionAssignments.Where(item =>
                    item.PositionId is not null
                    && closedPositionIds.Contains(item.PositionId)))
                {
                    var effectiveTo = oldAssignment.EffectiveFrom >= today
                        ? oldAssignment.EffectiveFrom.AddDays(1)
                        : today;
                    await _governance
                        .EndResponsibilityAssignmentAsync(
                            new ResponsibilityAssignmentEnd(
                                organizationId,
                                oldAssignment.AssignmentId,
                                effectiveTo,
                                oldAssignment.RowVersion,
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                    created.Add(new TemplateCreatedRecord(
                        "position_responsibility_ended",
                        oldAssignment.AssignmentId,
                        oldAssignment.PositionId!));
                }
            }
        }
        return positionIds;
    }

    private async Task ApplyResponsibilityAssignmentsAsync(
        string organizationId,
        string actor,
        DateOnly today,
        OrganizationTemplateContent toContent,
        Dictionary<string, string> unitIds,
        Dictionary<string, string> positionIds,
        Dictionary<string, string> responsibilityIds,
        List<TemplateCreatedRecord> created,
        CancellationToken cancellationToken)
    {
        foreach (var group in toContent.UnitResponsibilities.GroupBy(item => item.UnitElementKey))
        {
            if (!unitIds.TryGetValue(group.Key, out var unitId))
            {
                continue;
            }

            var existingAssignments = await _governance
                .ListResponsibilityAssignmentsAsync(
                    organizationId,
                    ResponsibilityTargetKinds.Unit,
                    unitId,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            var assignedResponsibilityIds = existingAssignments
                .Select(item => item.ResponsibilityId)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var link in group)
            {
                if (!responsibilityIds.TryGetValue(
                        link.ResponsibilityElementKey,
                        out var responsibilityId)
                    || !assignedResponsibilityIds.Add(responsibilityId))
                {
                    continue;
                }

                var result = await _governance
                    .CreateResponsibilityAssignmentAsync(
                        new ResponsibilityAssignmentCreate(
                            organizationId,
                            responsibilityId,
                            ResponsibilityTargetKinds.Unit,
                            null,
                            unitId,
                            null,
                            null,
                            null,
                            today,
                            null,
                            ResponsibilitySources.Template,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                created.Add(new TemplateCreatedRecord(
                    "unit_responsibility",
                    link.UnitElementKey + ":" + link.ResponsibilityElementKey,
                    result.Record.AssignmentId));
            }
        }

        foreach (var link in toContent.PositionResponsibilities)
        {
            if (!positionIds.TryGetValue(link.PositionElementKey, out var positionId)
                || !responsibilityIds.TryGetValue(
                    link.ResponsibilityElementKey,
                    out var responsibilityId))
            {
                continue;
            }

            var existingAssignments = await _governance
                .ListResponsibilityAssignmentsAsync(
                    organizationId,
                    ResponsibilityTargetKinds.Position,
                    positionId,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            if (existingAssignments.Any(item =>
                    string.Equals(
                        item.ResponsibilityId,
                        responsibilityId,
                        StringComparison.Ordinal)))
            {
                continue;
            }

            var result = await _governance
                .CreateResponsibilityAssignmentAsync(
                    new ResponsibilityAssignmentCreate(
                        organizationId,
                        responsibilityId,
                        ResponsibilityTargetKinds.Position,
                        null,
                        null,
                        positionId,
                        null,
                        null,
                        today,
                        null,
                        ResponsibilitySources.Template,
                        actor),
                    cancellationToken)
                .ConfigureAwait(false);
            created.Add(new TemplateCreatedRecord(
                "position_responsibility",
                link.PositionElementKey + ":" + link.ResponsibilityElementKey,
                result.Record.AssignmentId));
        }
    }
}
