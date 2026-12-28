using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

internal sealed partial class ReportingGenerationService
{
    private void RunAutomaticCleanup(DateTimeOffset now)
    {
        var last = _store.GetLastCleanupAt();
        if (last is not null
            && last.Value <= now
            && now - last.Value < TimeSpan.FromHours(24))
        {
            return;
        }

        _store.CleanupExpiredSnapshots(now);
    }

    private void AddTriggerMetadata(
        Dictionary<string, object?> metadata,
        ReportGenerationJobRecord job)
    {
        var trigger = _store.ListTriggersForGeneration(job.OrganizationId, job.GenerationId)
            .FirstOrDefault();
        if (trigger is null)
        {
            return;
        }

        metadata["triggerId"] = trigger.TriggerRecordId;
        metadata["triggerKey"] = trigger.TriggerKey;
        metadata["triggerKind"] = trigger.TriggerKind;
    }
}
