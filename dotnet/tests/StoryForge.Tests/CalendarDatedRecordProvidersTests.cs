using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using StoryForge.App.Security;
using StoryForge.App.Web.Calendar;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Opt-in dated overlays: default/All source validation, owner-backed mapping,
/// permissions, time zone/all-day behavior, project scope, partial failure and
/// read-only envelopes. These tests do not write calendar.db.
/// </summary>
public sealed class CalendarDatedRecordProvidersTests
{
    private static readonly DateTimeOffset From =
        new(2027, 3, 8, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To =
        new(2027, 3, 15, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Parser_uses_six_defaults_and_accepts_explicit_opt_in_overlays()
    {
        var defaultQuery = CalendarEntriesQueryParser.Parse(Query(
            ("from", "2027-03-08T00:00:00Z"),
            ("to", "2027-03-15T00:00:00Z")));
        Assert.Equal(CalendarEntryTypes.DefaultSources, defaultQuery.Sources);
        Assert.DoesNotContain(CalendarEntryTypes.ProjectMilestone, defaultQuery.Sources);
        Assert.DoesNotContain(CalendarEntryTypes.ReportSchedule, defaultQuery.Sources);

        var overlayQuery = CalendarEntriesQueryParser.Parse(Query(
            ("from", "2027-03-08T00:00:00Z"),
            ("to", "2027-03-15T00:00:00Z"),
            ("sources", "project_milestone,project_deliverable,approval_deadline,report_schedule")));
        Assert.Equal(
            [
                CalendarEntryTypes.ProjectMilestone,
                CalendarEntryTypes.ProjectDeliverable,
                CalendarEntryTypes.ApprovalDeadline,
                CalendarEntryTypes.ReportSchedule,
            ],
            overlayQuery.Sources);

        var error = Assert.Throws<CalendarRequestException>(() =>
            CalendarEntriesQueryParser.Parse(Query(
                ("from", "2027-03-08T00:00:00Z"),
                ("to", "2027-03-15T00:00:00Z"),
                ("sources", "project_milestone,nope"))));
        Assert.Contains("sources", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Milestone_provider_maps_all_day_fields_names_deep_links_and_dst_overlap()
    {
        using var temp = new TempDirectory();
        var (security, projects, rbac, user, organization) = Setup(temp.Path);
        var project = projects.CreateInOrganization(
            "Milestone project",
            null,
            null,
            user.UserId,
            organization.OrganizationId);
        var context = new CalendarEntriesContext(
            organization.OrganizationId,
            Principal(user.UserId, organization.OrganizationId),
            new DateTimeOffset(2027, 3, 14, 4, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 3, 15, 4, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 3, 13, 12, 0, 0, TimeSpan.Zero),
            "UTC",
            [CalendarEntryTypes.ProjectMilestone],
            [],
            null,
            null,
            null,
            false);
        _ = security;
        var reader = new ProjectDatedRecordCalendarReader(
            projects,
            new NullResolver());
        var provider = new CalendarProjectMilestoneEntryProvider(reader, rbac);

        var created = projects.CreateMilestone(
            Context(project, organization.OrganizationId, user.UserId, "ms-create-1"),
            new ProjectMilestoneCreateInput(
                "Launch",
                "SECRET_MILESTONE_DESCRIPTION",
                "2027-03-14",
                "America/New_York"),
            "UTC");
        Assert.Equal(ProjectDatedWriteOutcome.Success, created.Outcome);

        var outcome = provider.Query(context, CancellationToken.None);
        Assert.False(outcome.Forbidden);
        Assert.Null(outcome.UnavailableReason);
        var entry = Assert.Single(outcome.Entries).Entry;
        Assert.Equal(CalendarEntryTypes.ProjectMilestone, entry.EntryType);
        Assert.Equal("Launch", entry.Title);
        Assert.True(entry.AllDay);
        Assert.False(entry.PointInTime);
        Assert.Null(entry.StartAt);
        Assert.Null(entry.EndAt);
        Assert.Equal(new DateOnly(2027, 3, 14), entry.StartDate);
        Assert.Equal(new DateOnly(2027, 3, 15), entry.EndDateExclusive);
        Assert.Equal("America/New_York", entry.TimeZone);
        Assert.Equal("scheduled", entry.Status);
        Assert.Equal("details", entry.Visibility);
        Assert.False(entry.EditableInCalendar);
        Assert.Equal(1, entry.SourceVersion);
        Assert.Equal(
            $"/projects/{Uri.EscapeDataString(project.ProjectId)}#project-milestones",
            entry.DeepLink);
        Assert.Equal(
            [CalendarEntryActions.Open, CalendarEntryActions.EditInOwner],
            entry.AllowedActions);
        Assert.Equal(project.ProjectId, entry.Source.ProjectId);
        Assert.DoesNotContain(
            "SECRET_MILESTONE_DESCRIPTION",
            System.Text.Json.JsonSerializer.Serialize(entry),
            StringComparison.Ordinal);

        var overdueContext = context with
        {
            AsOf = new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero),
        };
        var overdue = Assert.Single(
            provider.Query(overdueContext, CancellationToken.None).Entries).Entry;
        Assert.Equal("overdue", overdue.Status);

        projects.SetStatus(project.ProjectId, ProjectStatuses.Archived);
        Assert.Empty(provider.Query(context, CancellationToken.None).Entries);
    }

    [Fact]
    public void Project_providers_filter_cross_org_archived_projects_and_use_project_update_for_actions()
    {
        using var temp = new TempDirectory();
        var (security, projects, rbac, owner, organization) = Setup(temp.Path);
        var member = security.CreateUserAccount("Member", "member", "salt", "hash");
        security.AddOrganizationMemberRoles(
            organization.OrganizationId,
            member.UserId,
            [RbacRoles.Viewer],
            owner.UserId);
        var visible = projects.CreateInOrganization(
            "Visible",
            null,
            null,
            owner.UserId,
            organization.OrganizationId);
        var second = projects.CreateInOrganization(
            "Second",
            null,
            null,
            owner.UserId,
            organization.OrganizationId);
        var archived = projects.CreateInOrganization(
            "Archived",
            null,
            null,
            owner.UserId,
            organization.OrganizationId);
        projects.SetStatus(archived.ProjectId, ProjectStatuses.Archived);
        var otherUser = security.CreateUserAccount("Other", "other", "salt", "hash");
        var otherOrganization = security.CreateOrganization(
            "Other org",
            null,
            otherUser.UserId);
        var foreign = projects.CreateInOrganization(
            "Foreign",
            null,
            null,
            otherUser.UserId,
            otherOrganization.OrganizationId);
        foreach (var project in new[] { visible, second, archived })
        {
            _ = projects.CreateMilestone(
                Context(project, organization.OrganizationId, owner.UserId, "ms-" + project.ProjectId),
                new ProjectMilestoneCreateInput(
                    "Milestone " + project.Name,
                    null,
                    "2027-03-10",
                    "UTC"),
                "UTC");
        }

        _ = projects.CreateMilestone(
            Context(foreign, otherOrganization.OrganizationId, otherUser.UserId, "ms-foreign"),
            new ProjectMilestoneCreateInput("Milestone Foreign", null, "2027-03-10", "UTC"),
            "UTC");

        var reader = new ProjectDatedRecordCalendarReader(projects, new NullResolver());
        var provider = new CalendarProjectMilestoneEntryProvider(reader, rbac);
        var memberContext = new CalendarEntriesContext(
            organization.OrganizationId,
            Principal(member.UserId, organization.OrganizationId),
            From,
            To,
            new DateTimeOffset(2027, 3, 9, 12, 0, 0, TimeSpan.Zero),
            "UTC",
            [CalendarEntryTypes.ProjectMilestone],
            [],
            null,
            null,
            null,
            false);
        var memberOutcome = provider.Query(memberContext, CancellationToken.None);
        Assert.Equal(2, memberOutcome.Entries.Count);
        Assert.DoesNotContain(memberOutcome.Entries, item => item.Entry.Title.Contains("Archived"));
        Assert.DoesNotContain(memberOutcome.Entries, item => item.Entry.Title.Contains("Foreign"));
        Assert.All(memberOutcome.Entries, item =>
            Assert.Equal([CalendarEntryActions.Open], item.Entry.AllowedActions));

        var filtered = provider.Query(
            memberContext with { ProjectId = second.ProjectId },
            CancellationToken.None);
        Assert.Equal("Milestone Second", Assert.Single(filtered.Entries).Entry.Title);

        var foreignFilter = provider.Query(
            memberContext with { ProjectId = foreign.ProjectId },
            CancellationToken.None);
        Assert.Empty(foreignFilter.Entries);

        var stranger = security.CreateUserAccount("Stranger", "stranger", "salt", "hash");
        var strangerContext = memberContext with
        {
            Principal = Principal(stranger.UserId, organization.OrganizationId),
        };
        Assert.True(provider.Query(strangerContext, CancellationToken.None).Forbidden);
    }

    [Fact]
    public void Deliverable_provider_uses_owner_status_and_read_only_deep_link()
    {
        using var temp = new TempDirectory();
        var (security, projects, rbac, user, organization) = Setup(temp.Path);
        _ = security;
        var project = projects.CreateInOrganization(
            "Deliverable project",
            null,
            null,
            user.UserId,
            organization.OrganizationId);
        var created = projects.CreateDeliverableTarget(
            Context(project, organization.OrganizationId, user.UserId, "pdt-create-1"),
            new ProjectDeliverableTargetCreateInput(
                "statement-of-work",
                "1.0.0",
                "document",
                "2027-03-10",
                "UTC"),
            "UTC");
        Assert.Equal(ProjectDatedWriteOutcome.Success, created.Outcome);
        var reader = new FakeDeliverableReader();
        var provider = new CalendarProjectDeliverableEntryProvider(reader, rbac);
        var context = new CalendarEntriesContext(
            organization.OrganizationId,
            Principal(user.UserId, organization.OrganizationId),
            From,
            To,
            new DateTimeOffset(2027, 3, 11, 12, 0, 0, TimeSpan.Zero),
            "UTC",
            [CalendarEntryTypes.ProjectDeliverable],
            [],
            null,
            null,
            null,
            false);

        foreach (var status in new[]
                 {
                     ProjectDeliverableTargetStatuses.Produced,
                     ProjectDeliverableTargetStatuses.Overdue,
                     ProjectDeliverableTargetStatuses.Scheduled,
                     ProjectDeliverableTargetStatuses.Unavailable,
                 })
        {
            reader.Items =
            [
                new ProjectDeliverableCalendarOccurrence(
                    created.Resource!.DeliverableTargetId,
                    project.ProjectId,
                    "statement-of-work",
                    "1.0.0",
                    "document",
                    "2027-03-10",
                    "UTC",
                    status,
                    3),
            ];
            var entry = Assert.Single(provider.Query(context, CancellationToken.None).Entries).Entry;
            Assert.Equal(status, entry.Status);
            Assert.True(entry.AllDay);
            Assert.Equal(new DateOnly(2027, 3, 10), entry.StartDate);
            Assert.Equal(new DateOnly(2027, 3, 11), entry.EndDateExclusive);
            Assert.Equal("document", entry.Title);
            Assert.Equal(
                $"/projects/{Uri.EscapeDataString(project.ProjectId)}#project-deliverables",
                entry.DeepLink);
            Assert.Equal(3, entry.SourceVersion);
            Assert.False(entry.EditableInCalendar);
            Assert.Equal(
                [CalendarEntryActions.Open, CalendarEntryActions.EditInOwner],
                entry.AllowedActions);
        }
    }

    [Fact]
    public void Approval_provider_maps_utc_point_deadline_and_only_opens_owner()
    {
        using var temp = new TempDirectory();
        var (security, projects, rbac, user, organization) = Setup(temp.Path);
        _ = security;
        var project = projects.CreateInOrganization(
            "Approval project",
            null,
            null,
            user.UserId,
            organization.OrganizationId);
        var reader = new FakeApprovalReader
        {
            Items =
            [
                new ApprovalDeadlineOccurrence(
                    "apr_1",
                    "run_1",
                    project.ProjectId,
                    "review",
                    "pkg",
                    "1.0.0",
                    From,
                    new DateTimeOffset(2027, 3, 9, 12, 0, 0, TimeSpan.Zero),
                    "America/New_York",
                    "overdue",
                    "Approval needed: pkg 1.0.0 · review",
                    "/runs/run_1#step-review"),
            ],
        };
        var provider = new CalendarApprovalDeadlineEntryProvider(reader, rbac);
        var context = new CalendarEntriesContext(
            organization.OrganizationId,
            Principal(user.UserId, organization.OrganizationId),
            From,
            To,
            new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero),
            "UTC",
            [CalendarEntryTypes.ApprovalDeadline],
            [],
            null,
            null,
            null,
            false);

        var entry = Assert.Single(provider.Query(context, CancellationToken.None).Entries).Entry;
        Assert.Equal(CalendarEntryTypes.ApprovalDeadline, entry.EntryType);
        Assert.False(entry.AllDay);
        Assert.True(entry.PointInTime);
        Assert.Equal(
            new DateTimeOffset(2027, 3, 9, 12, 0, 0, TimeSpan.Zero),
            entry.StartAt);
        Assert.Equal(entry.StartAt, entry.EndAt);
        Assert.Null(entry.StartDate);
        Assert.Equal("America/New_York", entry.TimeZone);
        Assert.Equal("overdue", entry.Status);
        Assert.Equal("/runs/run_1#step-review", entry.DeepLink);
        Assert.False(entry.EditableInCalendar);
        Assert.Equal([CalendarEntryActions.Open], entry.AllowedActions);
        Assert.Equal("apr_1", entry.Source.SourceId);
        Assert.Equal(project.ProjectId, entry.Source.ProjectId);
    }

    [Fact]
    public void Report_schedule_provider_requires_both_permissions_and_maps_occurrences()
    {
        using var temp = new TempDirectory();
        var (security, projects, rbac, owner, organization) = Setup(temp.Path);
        var project = projects.CreateInOrganization(
            "Schedule project",
            null,
            null,
            owner.UserId,
            organization.OrganizationId);
        var viewer = security.CreateUserAccount("Viewer", "viewer", "salt", "hash");
        security.SetProjectRoleAssignments(
            organization.OrganizationId,
            project.ProjectId,
            "user",
            viewer.UserId,
            [RbacRoles.Viewer],
            owner.UserId);
        var reader = new FakeScheduleReader
        {
            Result = new ReportScheduleOccurrenceResult(
            [
                new ReportScheduleOccurrence(
                    "2027-03-09T12:00:00Z",
                    "rule_1",
                    "trig_1",
                    "status-report",
                    1,
                    "default",
                    1,
                    "pdf",
                    "project",
                    project.ProjectId,
                    new DateTimeOffset(2027, 3, 9, 12, 0, 0, TimeSpan.Zero),
                    "America/New_York",
                    "running",
                    "/operations/rules?trigger=trig%3F1%26x",
                    "4",
                    true,
                    "status-report v1"),
            ],
            Truncated: false,
            Forbidden: false),
        };
        var provider = new CalendarReportScheduleEntryProvider(reader, rbac);
        var ownerContext = new CalendarEntriesContext(
            organization.OrganizationId,
            Principal(owner.UserId, organization.OrganizationId),
            From,
            To,
            new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero),
            "UTC",
            [CalendarEntryTypes.ReportSchedule],
            [],
            null,
            null,
            null,
            false);

        var outcome = provider.Query(ownerContext, CancellationToken.None);
        var entry = Assert.Single(outcome.Entries).Entry;
        Assert.Equal(CalendarEntryTypes.ReportSchedule, entry.EntryType);
        Assert.True(entry.PointInTime);
        Assert.False(entry.AllDay);
        Assert.Equal("running", entry.Status);
        Assert.Equal("America/New_York", entry.TimeZone);
        Assert.Equal("/operations/rules?trigger=trig%3F1%26x", entry.DeepLink);
        Assert.Equal("trig_1", entry.Source.SourceId);
        Assert.Equal(project.ProjectId, entry.Source.ProjectId);
        Assert.Equal(4, entry.SourceVersion);
        Assert.False(entry.EditableInCalendar);
        Assert.Equal(
            [CalendarEntryActions.Open, CalendarEntryActions.EditInOwner],
            entry.AllowedActions);
        Assert.True(reader.LastQuery!.HasReportingRead);
        Assert.True(reader.LastQuery.HasOperationsRulesRead);
        Assert.True(reader.LastQuery.CanEditInOwner);
        Assert.NotNull(reader.LastQuery.IsProjectVisible);
        Assert.True(reader.LastQuery.IsProjectVisible!(project.ProjectId));

        var viewerOutcome = provider.Query(
            ownerContext with
            {
                Principal = Principal(viewer.UserId, organization.OrganizationId),
            },
            CancellationToken.None);
        Assert.True(viewerOutcome.Forbidden);
        Assert.Empty(viewerOutcome.Entries);
        Assert.Equal(1, reader.CallCount);

        reader.Result = reader.Result with { Truncated = true };
        var truncated = provider.Query(ownerContext, CancellationToken.None);
        Assert.True(truncated.Truncated);
    }

    [Fact]
    public async Task Partial_failure_keeps_other_overlay_sources_and_creates_no_calendar_copy()
    {
        using var temp = new TempDirectory();
        var (security, projects, rbac, user, organization) = Setup(temp.Path);
        _ = security;
        var project = projects.CreateInOrganization(
            "Partial project",
            null,
            null,
            user.UserId,
            organization.OrganizationId);
        var failing = new DelegateOverlayProvider(
            CalendarEntryTypes.ProjectMilestone,
            (_, _) => throw new InvalidOperationException("owner failed"));
        var good = new CalendarProjectDeliverableEntryProvider(
            new FakeDeliverableReader
            {
                Items =
                [
                    new ProjectDeliverableCalendarOccurrence(
                        "pdt_1",
                        project.ProjectId,
                        "statement-of-work",
                        "1.0.0",
                        "document",
                        "2027-03-10",
                        "UTC",
                        ProjectDeliverableTargetStatuses.Scheduled,
                        1),
                ],
            },
            rbac);
        var approvals = new CalendarApprovalDeadlineEntryProvider(
            new FakeApprovalReader(),
            rbac);
        var schedules = new CalendarReportScheduleEntryProvider(
            new FakeScheduleReader { Result = new ReportScheduleOccurrenceResult([], false, false) },
            rbac);
        var service = new CalendarEntriesService(
        [
            failing,
            good,
            approvals,
            schedules,
        ]);
        var context = new CalendarEntriesContext(
            organization.OrganizationId,
            Principal(user.UserId, organization.OrganizationId),
            From,
            To,
            new DateTimeOffset(2027, 3, 9, 12, 0, 0, TimeSpan.Zero),
            "UTC",
            [
                CalendarEntryTypes.ProjectMilestone,
                CalendarEntryTypes.ProjectDeliverable,
                CalendarEntryTypes.ApprovalDeadline,
                CalendarEntryTypes.ReportSchedule,
            ],
            [],
            null,
            null,
            null,
            false);
        var response = await service.QueryAsync(
            context,
            0,
            200,
            "fp",
            DateTimeOffset.UtcNow,
            CancellationToken.None);
        Assert.Single(response.Entries);
        Assert.Equal(
            new[] { "unavailable", "ok", "ok", "ok" },
            response.SourceStatus.Select(status => status.Status).ToArray());
        Assert.Equal("provider_error", response.SourceStatus[0].ReasonCode);
        Assert.False(File.Exists(Path.Combine(temp.Path, "calendar.db")));
    }

    private static IQueryCollection Query(params (string Key, string Value)[] values)
    {
        var collection = new Dictionary<string, StringValues>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            collection[key] = value;
        }

        return new QueryCollection(collection);
    }

    private static (SecurityStore Security, ProjectStore Projects, RbacService Rbac, UserRecord User, OrganizationRecord Organization)
        Setup(string path)
    {
        var security = new SecurityStore(Path.Combine(path, "app.db"));
        var projects = new ProjectStore(Path.Combine(path, "runs.db"));
        var user = security.CreateUserAccount("Owner", "owner", "salt", "hash");
        var organization = security.CreateOrganization(
            "Calendar overlay org",
            null,
            user.UserId);
        var rbac = new RbacService(security, projects);
        return (security, projects, rbac, user, organization);
    }

    private static RbacPrincipal Principal(string userId, string organizationId) =>
        new(RbacPrincipal.UserType, userId, null, organizationId);

    private static ProjectSubresourceWriteContext Context(
        ProjectRecord project,
        string organizationId,
        string userId,
        string key) =>
        new(
            organizationId,
            project.ProjectId,
            userId,
            "POST test",
            key,
            "fingerprint-" + key);

    private sealed class NullResolver : IProjectDeliverableCatalogResolver
    {
        public ProjectDeliverableOutputDescriptor? Resolve(
            string organizationId,
            string workflowId,
            string workflowVersion,
            string outputName) => null;
    }

    private sealed class FakeDeliverableReader : IProjectDeliverableCalendarReader
    {
        public IReadOnlyList<ProjectDeliverableCalendarOccurrence> Items { get; set; } = [];

        public ProjectDeliverableCalendarResult ListDeliverableTargetOccurrences(
            ProjectDeliverableCalendarQuery query) =>
            new(Items, false);
    }

    private sealed class FakeApprovalReader : IApprovalDeadlineCalendarReader
    {
        public IReadOnlyList<ApprovalDeadlineOccurrence> Items { get; set; } = [];

        public ApprovalDeadlineCalendarResult ListApprovalDeadlineOccurrences(
            ApprovalDeadlineCalendarQuery query) =>
            new(Items, false);
    }

    private sealed class FakeScheduleReader : IOperationsReportScheduleReader
    {
        public ReportScheduleOccurrenceResult Result { get; set; } =
            new([], false, false);

        public ReportScheduleOccurrenceQuery? LastQuery { get; private set; }

        public int CallCount { get; private set; }

        public ReportScheduleOccurrenceResult ListReportScheduleOccurrences(
            ReportScheduleOccurrenceQuery query)
        {
            CallCount++;
            LastQuery = query;
            return Result;
        }
    }

    private sealed class DelegateOverlayProvider(
        string source,
        Func<CalendarEntriesContext, CancellationToken, CalendarProviderOutcome> query)
        : ICalendarEntryProvider
    {
        public string Source => source;

        public CalendarProviderOutcome Query(
            CalendarEntriesContext context,
            CancellationToken cancellationToken) =>
            query(context, cancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-overlay-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
