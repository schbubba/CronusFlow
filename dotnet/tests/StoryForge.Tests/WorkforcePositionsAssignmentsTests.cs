using Microsoft.Extensions.DependencyInjection;
using StoryForge.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class WorkforcePositionsAssignmentsTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static async Task<PositionScope> OpenAsync(string name)
    {
        var database = new SqliteTestDatabase(name);
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, database.DataDirectory));
        await coordinator.MigrateAsync(
                [WorkforceModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
        var services = new ServiceCollection();
        services.AddWorkforceData(Path.Combine(
            database.DataDirectory,
            WorkforceModuleDatabase.DatabaseFileName));
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var clock = new FixedClock(Now);
        var members = new WorkforceMemberService(
            sp.GetRequiredService<IWorkforceMemberRepository>(),
            clock);
        var agents = new WorkforceAgentService(
            sp.GetRequiredService<IWorkforceAgentRepository>(),
            clock);
        var jobs = new WorkforceJobService(
            sp.GetRequiredService<IWorkforceJobRepository>(),
            clock);
        var units = new FakeUnitDirectory();
        var positions = new WorkforcePositionService(
            sp.GetRequiredService<IWorkforcePositionRepository>(),
            units,
            sp.GetRequiredService<IWorkforceJobRepository>(),
            clock);
        var assignments = new WorkforcePositionAssignmentService(
            sp.GetRequiredService<IWorkforceAssignmentRepository>(),
            sp.GetRequiredService<IWorkforcePositionRepository>(),
            sp.GetRequiredService<IWorkforceMemberRepository>(),
            sp.GetRequiredService<IWorkforceAgentRepository>(),
            clock);
        var reporting = new WorkforceMemberReportingService(
            sp.GetRequiredService<IWorkforceReportingRepository>(),
            sp.GetRequiredService<IWorkforcePositionRepository>(),
            sp.GetRequiredService<IWorkforceMemberRepository>(),
            sp.GetRequiredService<IWorkforceAgentRepository>(),
            clock);
        return new PositionScope(
            database, provider, scope, members, agents, jobs, units, positions, assignments, reporting);
    }

    private static async Task<JobVersionDetail> CreateJobAsync(
        PositionScope wf,
        string org,
        string code,
        DateOnly effectiveFrom)
    {
        var definition = await wf.Jobs.CreateDefinitionAsync(
            new JobDefinitionCreate(org, code, null, "user_owner"),
            CancellationToken.None);
        var version = await wf.Jobs.CreateVersionAsync(
            new JobVersionCreate(
                org,
                definition.Record.JobDefinitionId,
                1,
                "Analyst",
                null,
                "Analyst role",
                null,
                effectiveFrom,
                null,
                ["Analyse data"],
                "user_owner"),
            CancellationToken.None);
        var published = await wf.Jobs.PublishVersionAsync(
            new JobVersionPublish(
                org,
                version.Record.Version.JobVersionId,
                version.Record.Version.RowVersion,
                "user_owner"),
            CancellationToken.None);
        return published.Record;
    }

    private static async Task<HumanMemberRecord> CreateMemberAsync(
        PositionScope wf,
        string org,
        string given)
    {
        var result = await wf.Members.CreateMemberAsync(
            new HumanMemberCreate(
                org,
                given,
                "Tester",
                null,
                EngagementTypes.Employee,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        return result.Record;
    }

    [Fact]
    public async Task Position_validates_unit_job_version_and_versions_with_history()
    {
        await using var wf = await OpenAsync("storyforge-workforce-positions");
        const string org = "org_alpha";
        const string other = "org_beta";
        wf.Units.Add("unit_a", org, "active");
        wf.Units.Add("unit_b", other, "active");
        wf.Units.Add("unit_a2", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        var member = await CreateMemberAsync(wf, org, "Ada");

        var foreign = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Positions.CreatePositionAsync(
                new PositionCreate(
                    org,
                    "unit_b",
                    job.Version.JobDefinitionId,
                    job.Version.JobVersionId,
                    "POS-1",
                    null,
                    null,
                    1,
                    null,
                    PositionStatuses.Active,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.PositionUnitInvalid, foreign.Code);
        Assert.Empty(await wf.Positions.ListPositionsAsync(
            org, true, null, null, CancellationToken.None));

        var created = await wf.Positions.CreatePositionAsync(
            new PositionCreate(
                org,
                "unit_a",
                job.Version.JobDefinitionId,
                job.Version.JobVersionId,
                "POS-1",
                "Senior Analyst",
                "L2",
                1,
                "employee,contractor",
                PositionStatuses.Active,
                new DateOnly(2026, 1, 1),
                null,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal("workforce.position.created", created.Event.EventType);
        Assert.Equal("pos_", created.Record.PositionId[..4]);

        await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                created.Record.PositionId,
                ReportingHolderKinds.Human,
                member.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);

        var versioned = await wf.Positions.VersionPositionAsync(
            new PositionVersion(
                org,
                created.Record.PositionId,
                "unit_a2",
                job.Version.JobVersionId,
                new DateOnly(2026, 6, 1),
                1,
                "user_owner",
                "Moved team"),
            CancellationToken.None);
        Assert.Equal("workforce.position.versioned", versioned.Event.EventType);
        Assert.Equal(created.Record.PositionId, versioned.Record.SupersedesPositionId);
        Assert.Equal("POS-1", versioned.Record.Code);
        Assert.Equal("unit_a2", versioned.Record.UnitId);
        var old = await wf.Positions.GetPositionAsync(
            org, created.Record.PositionId, CancellationToken.None);
        Assert.NotNull(old);
        Assert.Equal(PositionStatuses.Closed, old!.Status);
        Assert.Equal(new DateOnly(2026, 6, 1), old.EffectiveTo);
        var oldAssignments = await wf.Assignments.ListAssignmentsAsync(
            org, created.Record.PositionId, true, CancellationToken.None);
        Assert.Single(oldAssignments);
        Assert.Equal(created.Record.PositionId, oldAssignments[0].PositionId);

        var responsibilities = await wf.Positions.AddResponsibilityAsync(
            new PositionResponsibilityCreate(
                org,
                versioned.Record.PositionId,
                "resp_safety",
                5,
                new DateOnly(2026, 6, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal("workforce.position.responsibility_added", responsibilities.Event.EventType);
        var ended = await wf.Positions.EndResponsibilityAsync(
            new PositionResponsibilityEnd(
                org,
                responsibilities.Record.PositionResponsibilityId,
                new DateOnly(2026, 7, 1),
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 7, 1), ended.Record.EffectiveTo);
    }

    [Fact]
    public async Task Position_reporting_rejects_self_and_cycles_and_archive_precheck_counts_open()
    {
        await using var wf = await OpenAsync("storyforge-workforce-position-reporting");
        const string org = "org_alpha";
        wf.Units.Add("unit_a", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        async Task<PositionRecord> CreatePosition(string code)
        {
            var result = await wf.Positions.CreatePositionAsync(
                new PositionCreate(
                    org,
                    "unit_a",
                    job.Version.JobDefinitionId,
                    job.Version.JobVersionId,
                    code,
                    null,
                    null,
                    1,
                    null,
                    PositionStatuses.Active,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None);
            return result.Record;
        }

        var a = await CreatePosition("A");
        var b = await CreatePosition("B");
        var c = await CreatePosition("C");
        var self = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Positions.AddReportingRelationshipAsync(
                new PositionReportingCreate(
                    org,
                    a.PositionId,
                    a.PositionId,
                    PositionReportingRelationshipTypes.Administrative,
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.PositionReportingSelf, self.Code);
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                a.PositionId,
                b.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                b.PositionId,
                c.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        var cycle = await Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Positions.AddReportingRelationshipAsync(
                new PositionReportingCreate(
                    org,
                    c.PositionId,
                    a.PositionId,
                    PositionReportingRelationshipTypes.Administrative,
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.PositionCycle, cycle.Code);
        var repo = wf.Scope.ServiceProvider.GetRequiredService<IWorkforcePositionRepository>();
        Assert.Equal(3, await repo.CountOpenPositionsInUnitAsync(org, "unit_a", CancellationToken.None));
    }

    [Fact]
    public async Task Position_reporting_cycles_are_checked_across_effective_date_windows()
    {
        await using var wf = await OpenAsync("storyforge-workforce-reporting-cycle-windows");
        const string org = "org_alpha";
        wf.Units.Add("unit_a", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));

        async Task<PositionRecord> CreatePosition(string code)
        {
            var result = await wf.Positions.CreatePositionAsync(
                new PositionCreate(
                    org,
                    "unit_a",
                    job.Version.JobDefinitionId,
                    job.Version.JobVersionId,
                    code,
                    null,
                    null,
                    1,
                    null,
                    PositionStatuses.Active,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None);
            return result.Record;
        }

        var a = await CreatePosition("A");
        var b = await CreatePosition("B");
        var c = await CreatePosition("C");
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                b.PositionId,
                c.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 3, 1),
                new DateOnly(2026, 6, 1),
                "user_owner"),
            CancellationToken.None);
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                c.PositionId,
                a.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 4, 1),
                new DateOnly(2026, 5, 1),
                "user_owner"),
            CancellationToken.None);

        var finiteCycle = await Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Positions.AddReportingRelationshipAsync(
                new PositionReportingCreate(
                    org,
                    a.PositionId,
                    b.PositionId,
                    PositionReportingRelationshipTypes.Administrative,
                    new DateOnly(2026, 1, 1),
                    new DateOnly(2026, 5, 1),
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.PositionCycle, finiteCycle.Code);
    }

    [Fact]
    public async Task Assignments_enforce_headcount_vacancy_history_and_cross_organization_holders()
    {
        await using var wf = await OpenAsync("storyforge-workforce-assignments");
        const string org = "org_alpha";
        const string other = "org_beta";
        wf.Units.Add("unit_a", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        var member = await CreateMemberAsync(wf, org, "Ada");
        var otherMember = await CreateMemberAsync(wf, org, "Grace");
        var foreignMember = await CreateMemberAsync(wf, other, "Eve");

        async Task<PositionRecord> CreatePosition(string code)
        {
            var result = await wf.Positions.CreatePositionAsync(
                new PositionCreate(
                    org,
                    "unit_a",
                    job.Version.JobDefinitionId,
                    job.Version.JobVersionId,
                    code,
                    null,
                    null,
                    1,
                    null,
                    PositionStatuses.Active,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None);
            return result.Record;
        }

        var p1 = await CreatePosition("POS-1");
        var p2 = await CreatePosition("POS-2");
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                p1.PositionId,
                p2.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);

        var foreign = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Assignments.CreateAssignmentAsync(
                new PositionAssignmentCreate(
                    org,
                    p1.PositionId,
                    ReportingHolderKinds.Human,
                    foreignMember.MemberId,
                    null,
                    PositionAssignmentTypes.Primary,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AssignmentHolderInvalid, foreign.Code);

        var primary = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                p1.PositionId,
                ReportingHolderKinds.Human,
                member.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var over = await Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Assignments.CreateAssignmentAsync(
                new PositionAssignmentCreate(
                    org,
                    p1.PositionId,
                    ReportingHolderKinds.Human,
                    member.MemberId,
                    null,
                    PositionAssignmentTypes.Primary,
                    new DateOnly(2026, 2, 1),
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AssignmentHeadcount, over.Code);

        foreach (var type in new[]
                 {
                     PositionAssignmentTypes.Temporary,
                     PositionAssignmentTypes.Acting,
                     PositionAssignmentTypes.Concurrent,
                     PositionAssignmentTypes.Deputy,
                 })
        {
            await wf.Assignments.CreateAssignmentAsync(
                new PositionAssignmentCreate(
                    org,
                    p1.PositionId,
                    ReportingHolderKinds.Human,
                    member.MemberId,
                    null,
                    type,
                    new DateOnly(2026, 2, 1),
                    new DateOnly(2026, 3, 1),
                    null,
                    "user_owner"),
                CancellationToken.None);
        }

        var vacancy = await wf.Assignments.GetVacancyAsync(
            org, p1.PositionId, new DateOnly(2026, 2, 15), CancellationToken.None);
        Assert.NotNull(vacancy);
        Assert.False(vacancy!.Vacant);
        Assert.True(vacancy.CoveringCount >= 3);

        var concurrentOnly = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                p2.PositionId,
                ReportingHolderKinds.Human,
                member.MemberId,
                null,
                PositionAssignmentTypes.Concurrent,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var p2Vacancy = await wf.Assignments.GetVacancyAsync(
            org, p2.PositionId, new DateOnly(2026, 2, 15), CancellationToken.None);
        Assert.NotNull(p2Vacancy);
        Assert.True(p2Vacancy!.Vacant);
        Assert.Equal(0, p2Vacancy.CoveringCount);

        var planned = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                p2.PositionId,
                ReportingHolderKinds.Human,
                otherMember.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner",
                Status: PositionAssignmentStatuses.Planned),
            CancellationToken.None);
        Assert.Equal(PositionAssignmentStatuses.Planned, planned.Record.Status);
        var plannedVacancy = await wf.Assignments.GetVacancyAsync(
            org, p2.PositionId, new DateOnly(2026, 2, 15), CancellationToken.None);
        Assert.True(plannedVacancy!.Vacant);
        Assert.Equal(0, plannedVacancy.CoveringCount);
        var plannedEnd = await Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Assignments.EndAssignmentAsync(
                new PositionAssignmentEnd(
                    org,
                    planned.Record.AssignmentId,
                    new DateOnly(2026, 4, 1),
                    1,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AssignmentStatus, plannedEnd.Code);
        var activated = await wf.Assignments.ActivateAssignmentAsync(
            new PositionAssignmentStatusChange(
                org,
                planned.Record.AssignmentId,
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(PositionAssignmentStatuses.Active, activated.Record.Status);
        var activatedVacancy = await wf.Assignments.GetVacancyAsync(
            org, p2.PositionId, new DateOnly(2026, 2, 15), CancellationToken.None);
        Assert.False(activatedVacancy!.Vacant);
        Assert.Equal(1, activatedVacancy.CoveringCount);

        var plannedCancelled = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                p2.PositionId,
                ReportingHolderKinds.Human,
                otherMember.MemberId,
                null,
                PositionAssignmentTypes.Deputy,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner",
                Status: PositionAssignmentStatuses.Planned),
            CancellationToken.None);
        var cancelled = await wf.Assignments.CancelAssignmentAsync(
            new PositionAssignmentStatusChange(
                org,
                plannedCancelled.Record.AssignmentId,
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(PositionAssignmentStatuses.Cancelled, cancelled.Record.Status);

        var ended = await wf.Assignments.EndAssignmentAsync(
            new PositionAssignmentEnd(
                org,
                primary.Record.AssignmentId,
                new DateOnly(2026, 4, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(PositionAssignmentStatuses.Ended, ended.Record.Status);
        Assert.Equal(new DateOnly(2026, 4, 1), ended.Record.EndDate);
        Assert.Single(await wf.Assignments.ListAssignmentsAsync(
            org, p1.PositionId, true, CancellationToken.None),
            item => item.AssignmentId == primary.Record.AssignmentId);
        Assert.DoesNotContain(
            await wf.Assignments.ListAssignmentsAsync(
                org, p1.PositionId, false, CancellationToken.None),
            item => item.AssignmentId == primary.Record.AssignmentId);
        var historical = await wf.Assignments.GetVacancyAsync(
            org, p1.PositionId, new DateOnly(2026, 2, 15), CancellationToken.None);
        Assert.False(historical!.Vacant);
        var afterEnd = await wf.Assignments.GetVacancyAsync(
            org, p1.PositionId, new DateOnly(2026, 5, 1), CancellationToken.None);
        Assert.True(afterEnd!.Vacant);
        var dayBeforeEnd = await wf.Assignments.GetVacancyAsync(
            org, p1.PositionId, new DateOnly(2026, 3, 31), CancellationToken.None);
        Assert.False(dayBeforeEnd!.Vacant);
        var onEndDate = await wf.Assignments.GetVacancyAsync(
            org, p1.PositionId, new DateOnly(2026, 4, 1), CancellationToken.None);
        Assert.True(onEndDate!.Vacant);
        var historicalReporting = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            member.MemberId,
            null,
            new DateOnly(2026, 3, 15),
            CancellationToken.None);
        Assert.NotNull(historicalReporting);
        Assert.Equal(p2.PositionId, historicalReporting!.ManagerPositionId);
        var reportingOnEndDate = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            member.MemberId,
            null,
            new DateOnly(2026, 4, 1),
            CancellationToken.None);
        Assert.Null(reportingOnEndDate);
        Assert.NotEqual(concurrentOnly.Record.AssignmentId, primary.Record.AssignmentId);
    }

    [Fact]
    public async Task Assignment_activation_revalidates_holder_and_vacancy_list_uses_half_open_dates()
    {
        await using var wf = await OpenAsync("storyforge-workforce-assignment-activation");
        const string org = "org_alpha";
        wf.Units.Add("unit_a", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        var leaving = await CreateMemberAsync(wf, org, "Leaving");
        var active = await CreateMemberAsync(wf, org, "Active");
        var position = await wf.Positions.CreatePositionAsync(
            new PositionCreate(
                org,
                "unit_a",
                job.Version.JobDefinitionId,
                job.Version.JobVersionId,
                "POS-1",
                null,
                null,
                1,
                null,
                PositionStatuses.Active,
                new DateOnly(2026, 1, 1),
                null,
                null,
                null,
                "user_owner"),
            CancellationToken.None);

        var planned = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                position.Record.PositionId,
                ReportingHolderKinds.Human,
                leaving.MemberId,
                null,
                PositionAssignmentTypes.Deputy,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner",
                Status: PositionAssignmentStatuses.Planned),
            CancellationToken.None);
        await wf.Members.EndMemberAsync(
            new HumanMemberEnd(
                org,
                leaving.MemberId,
                new DateOnly(2026, 2, 1),
                "Left",
                1,
                "user_owner"),
            CancellationToken.None);
        var endedHolder = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Assignments.ActivateAssignmentAsync(
                new PositionAssignmentStatusChange(
                    org,
                    planned.Record.AssignmentId,
                    1,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AssignmentHolderInvalid, endedHolder.Code);

        var primary = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                position.Record.PositionId,
                ReportingHolderKinds.Human,
                active.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Assignments.EndAssignmentAsync(
            new PositionAssignmentEnd(
                org,
                primary.Record.AssignmentId,
                new DateOnly(2026, 5, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        var beforeEnd = await wf.Assignments.ListVacanciesAsync(
            org, new DateOnly(2026, 4, 30), CancellationToken.None);
        Assert.False(beforeEnd.Single().Vacant);
        Assert.Equal(1, beforeEnd.Single().CoveringCount);
        var onEnd = await wf.Assignments.ListVacanciesAsync(
            org, new DateOnly(2026, 5, 1), CancellationToken.None);
        Assert.True(onEnd.Single().Vacant);
        Assert.Equal(0, onEnd.Single().CoveringCount);
    }

    [Fact]
    public async Task Reporting_resolution_uses_explicit_override_and_historical_position_line()
    {
        await using var wf = await OpenAsync("storyforge-workforce-reporting");
        const string org = "org_alpha";
        wf.Units.Add("unit_a", org, "active");
        wf.Units.Add("unit_a2", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        var ada = await CreateMemberAsync(wf, org, "Ada");
        var bob = await CreateMemberAsync(wf, org, "Bob");
        var carol = await CreateMemberAsync(wf, org, "Carol");

        async Task<PositionRecord> CreatePosition(string code)
        {
            var result = await wf.Positions.CreatePositionAsync(
                new PositionCreate(
                    org,
                    "unit_a",
                    job.Version.JobDefinitionId,
                    job.Version.JobVersionId,
                    code,
                    null,
                    null,
                    1,
                    null,
                    PositionStatuses.Active,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None);
            return result.Record;
        }

        var worker = await CreatePosition("WORKER");
        var manager1 = await CreatePosition("MANAGER-1");
        var manager2 = await CreatePosition("MANAGER-2");
        var report = await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                worker.PositionId,
                manager1.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                worker.PositionId,
                ReportingHolderKinds.Human,
                ada.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);

        var before = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            ada.MemberId,
            null,
            new DateOnly(2026, 3, 1),
            CancellationToken.None);
        Assert.NotNull(before);
        Assert.Equal("position", before!.Source);
        Assert.Equal(manager1.PositionId, before.ManagerPositionId);

        await wf.Positions.EndReportingRelationshipAsync(
            new PositionReportingEnd(
                org,
                report.Record.PositionReportingId,
                new DateOnly(2026, 4, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                worker.PositionId,
                manager2.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 4, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        var historical = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            ada.MemberId,
            null,
            new DateOnly(2026, 3, 15),
            CancellationToken.None);
        Assert.Equal(manager1.PositionId, historical!.ManagerPositionId);
        var current = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            ada.MemberId,
            null,
            new DateOnly(2026, 5, 1),
            CancellationToken.None);
        Assert.Equal(manager2.PositionId, current!.ManagerPositionId);

        var explicitLine = await wf.Reporting.CreateReportingLineAsync(
            new MemberReportingLineCreate(
                org,
                ReportingHolderKinds.Human,
                ada.MemberId,
                null,
                ReportingManagerKinds.Human,
                bob.MemberId,
                null,
                null,
                ReportingLineRelationshipTypes.Administrative,
                new DateOnly(2026, 3, 1),
                null,
                "Direct lead",
                "user_owner"),
            CancellationToken.None);
        var overridden = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            ada.MemberId,
            null,
            new DateOnly(2026, 3, 15),
            CancellationToken.None);
        Assert.Equal("explicit", overridden!.Source);
        Assert.Equal(bob.MemberId, overridden.ManagerHumanMemberId);
        await wf.Reporting.EndReportingLineAsync(
            new MemberReportingLineEnd(
                org,
                explicitLine.Record.ReportingLineId,
                new DateOnly(2026, 4, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        var afterExplicit = await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            ada.MemberId,
            null,
            new DateOnly(2026, 5, 1),
            CancellationToken.None);
        Assert.Equal("position", afterExplicit!.Source);
        Assert.Equal(manager2.PositionId, afterExplicit.ManagerPositionId);
        Assert.NotEqual(carol.MemberId, ada.MemberId);

        var self = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Reporting.CreateReportingLineAsync(
                new MemberReportingLineCreate(
                    org,
                    ReportingHolderKinds.Human,
                    ada.MemberId,
                    null,
                    ReportingManagerKinds.Human,
                    ada.MemberId,
                    null,
                    null,
                    ReportingLineRelationshipTypes.Functional,
                    new DateOnly(2026, 6, 1),
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.ReportingSelf, self.Code);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeUnitDirectory : IWorkforceUnitDirectory
    {
        private readonly Dictionary<string, WorkforceUnitLookup> _units =
            new(StringComparer.Ordinal);

        public void Add(string unitId, string organizationId, string status) =>
            _units[$"{organizationId}:{unitId}"] =
                new WorkforceUnitLookup(unitId, organizationId, status);

        public Task<WorkforceUnitLookup?> GetUnitAsync(
            string organizationId,
            string unitId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_units.GetValueOrDefault($"{organizationId}:{unitId}"));
    }

    private sealed class PositionScope(
        SqliteTestDatabase database,
        ServiceProvider provider,
        IServiceScope scope,
        IWorkforceMemberService members,
        IWorkforceAgentService agents,
        IWorkforceJobService jobs,
        FakeUnitDirectory units,
        IWorkforcePositionService positions,
        IWorkforcePositionAssignmentService assignments,
        IWorkforceMemberReportingService reporting) : IAsyncDisposable
    {
        public IServiceScope Scope { get; } = scope;
        public IWorkforceMemberService Members { get; } = members;
        public IWorkforceAgentService Agents { get; } = agents;
        public IWorkforceJobService Jobs { get; } = jobs;
        public FakeUnitDirectory Units { get; } = units;
        public IWorkforcePositionService Positions { get; } = positions;
        public IWorkforcePositionAssignmentService Assignments { get; } = assignments;
        public IWorkforceMemberReportingService Reporting { get; } = reporting;

        public async ValueTask DisposeAsync()
        {
            Scope.Dispose();
            await provider.DisposeAsync().ConfigureAwait(false);
            database.Dispose();
        }
    }
}
