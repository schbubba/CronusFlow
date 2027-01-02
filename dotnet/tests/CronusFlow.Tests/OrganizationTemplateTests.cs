using Microsoft.Data.Sqlite;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationTemplateTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    private static string DbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, OrganizationModuleDatabase.DatabaseFileName);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static async Task SeedOrganizationAsync(string path, string organizationId)
    {
        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization(organizationId));
        var repository = new OrganizationRepository(context);
        await repository.CreateAsync(
                new OrganizationRecord(
                    organizationId,
                    "Organization " + organizationId,
                    null,
                    null,
                    OrganizationKinds.Company,
                    OrganizationStatuses.Active,
                    null,
                    null,
                    Now,
                    Now,
                    1),
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeReferenceDirectory : IOrganizationTemplateReferenceDirectory
    {
        public HashSet<string> Workflows { get; } =
            new(StringComparer.OrdinalIgnoreCase) { "wf-intake" };

        public HashSet<string> Authorities { get; } =
            new(StringComparer.OrdinalIgnoreCase) { "purchase.approve" };

        public Task<bool> WorkflowPackageExistsAsync(
            string? organizationId,
            string workflowPackageKey,
            CancellationToken cancellationToken) =>
            Task.FromResult(Workflows.Contains(workflowPackageKey));

        public Task<bool> AuthorityCodeExistsAsync(
            string? organizationId,
            string authorityCode,
            CancellationToken cancellationToken) =>
            Task.FromResult(Authorities.Contains(authorityCode));
    }

    private sealed class FakeWorkforceDirectory : IOrganizationWorkforceDirectory
    {
        public Task<bool> MemberExistsAsync(
            string organizationId,
            string memberId,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<bool> AgentExistsAsync(
            string organizationId,
            string agentId,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<bool> PositionExistsAsync(
            string organizationId,
            string positionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(positionId.StartsWith("pos_", StringComparison.Ordinal));
    }

    private sealed class FakeWorkforceTarget : IOrganizationTemplateWorkforceTarget
    {
        private int _counter;

        public List<(string OrganizationId, string? VersionId, TemplateProvisionedRecord Record)>
            Stored { get; } = [];

        public List<(string PositionId, string ReportsToPositionId)> Reporting { get; } = [];

        public List<(string ElementKey, string JobDefinitionId, DateOnly EffectiveFrom)> JobVersions
        { get; } = [];

        public List<(string ElementKey, string PositionId, string UnitId, string JobVersionId,
            string? TitleOverride, int Headcount)> PositionUpdates { get; } = [];

        public bool FailOnPosition { get; set; }

        public bool FailOnReporting { get; set; }

        public bool Compensated { get; private set; }

        public Task<IReadOnlyList<TemplateProvisionedRecord>> ListProvisionedAsync(
            string organizationId,
            string? templateVersionId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TemplateProvisionedRecord>>(
                Stored
                    .Where(item => item.OrganizationId == organizationId
                        && (templateVersionId is null || item.VersionId == templateVersionId))
                    .Select(item => item.Record)
                    .ToArray());

        public Task<IReadOnlyList<string>> ListJobDefinitionCodesAsync(
            string organizationId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(
                Stored
                    .Where(item => item.OrganizationId == organizationId
                        && item.Record.Kind == "job_definition")
                    .Select(item => item.Record.ElementKey)
                    .ToArray());

        public Task<IReadOnlyList<string>> ListOpenPositionCodesAsync(
            string organizationId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(
                Stored
                    .Where(item => item.OrganizationId == organizationId
                        && item.Record.Kind == "position")
                    .Select(item => item.Record.ElementKey)
                    .ToArray());

        public Task<TemplateJobProvisionResult> CreateJobAsync(
            string organizationId,
            string templateVersionId,
            TemplateJobProvisionRequest request,
            string actorPrincipalId,
            CancellationToken cancellationToken)
        {
            var jobDefinitionId = $"jobdef_{++_counter}";
            var jobVersionId = $"jobver_{++_counter}";
            Stored.Add((
                organizationId,
                templateVersionId,
                new TemplateProvisionedRecord(
                    "job_definition",
                    request.ElementKey,
                    jobDefinitionId,
                    jobVersionId)));
            return Task.FromResult(new TemplateJobProvisionResult(
                request.ElementKey,
                jobDefinitionId,
                jobVersionId));
        }

        public Task<TemplateJobProvisionResult> CreateJobVersionAsync(
            string organizationId,
            string templateVersionId,
            string jobDefinitionId,
            TemplateJobProvisionRequest request,
            string actorPrincipalId,
            CancellationToken cancellationToken)
        {
            var jobVersionId = $"jobver_{++_counter}";
            Stored.Add((
                organizationId,
                templateVersionId,
                new TemplateProvisionedRecord(
                    "job_definition",
                    request.ElementKey,
                    jobDefinitionId,
                    jobVersionId)));
            Stored.Add((
                organizationId,
                templateVersionId,
                new TemplateProvisionedRecord(
                    "job_version",
                    request.ElementKey,
                    jobVersionId,
                    jobDefinitionId)));
            JobVersions.Add((request.ElementKey, jobDefinitionId, request.EffectiveFrom));
            return Task.FromResult(new TemplateJobProvisionResult(
                request.ElementKey,
                jobDefinitionId,
                jobVersionId));
        }

        public Task<TemplatePositionProvisionResult> CreatePositionAsync(
            string organizationId,
            string templateVersionId,
            TemplatePositionProvisionRequest request,
            string actorPrincipalId,
            CancellationToken cancellationToken)
        {
            if (FailOnPosition)
            {
                throw new InvalidOperationException("Simulated workforce failure.");
            }

            var positionId = $"pos_{++_counter}";
            Stored.Add((
                organizationId,
                templateVersionId,
                new TemplateProvisionedRecord("position", request.ElementKey, positionId)));
            return Task.FromResult(new TemplatePositionProvisionResult(
                request.ElementKey,
                positionId));
        }

        public Task<TemplatePositionProvisionResult> UpdatePositionAsync(
            string organizationId,
            string templateVersionId,
            string elementKey,
            string positionId,
            string unitId,
            string jobDefinitionId,
            string jobVersionId,
            string? titleOverride,
            int headcount,
            DateOnly effectiveFrom,
            string actorPrincipalId,
            CancellationToken cancellationToken)
        {
            if (FailOnPosition)
            {
                throw new InvalidOperationException("Simulated workforce failure.");
            }

            if (!Stored.Any(item => item.OrganizationId == organizationId
                    && item.Record.Kind == "position"
                    && item.Record.RecordId == positionId))
            {
                throw new InvalidOperationException($"Position '{positionId}' was not found.");
            }

            var nextPositionId = $"pos_{++_counter}";
            var previous = Stored
                .Last(item => item.OrganizationId == organizationId
                    && item.Record.Kind == "position"
                    && item.Record.ElementKey == elementKey);
            Stored.RemoveAll(item => item.OrganizationId == organizationId
                && item.Record.Kind == "position"
                && item.Record.ElementKey == elementKey);
            Stored.Add((
                previous.OrganizationId,
                previous.VersionId,
                new TemplateProvisionedRecord(
                    "position_closed", elementKey, previous.Record.RecordId)));
            Stored.Add((
                organizationId,
                templateVersionId,
                new TemplateProvisionedRecord("position", elementKey, nextPositionId)));
            PositionUpdates.Add((
                elementKey,
                nextPositionId,
                unitId,
                jobVersionId,
                titleOverride,
                headcount));
            return Task.FromResult(new TemplatePositionProvisionResult(
                elementKey,
                nextPositionId));
        }

        public Task AddPositionReportingAsync(
            string organizationId,
            string positionId,
            string reportsToPositionId,
            string relationshipType,
            DateOnly effectiveFrom,
            string actorPrincipalId,
            CancellationToken cancellationToken)
        {
            if (FailOnReporting)
            {
                throw new InvalidOperationException("Simulated reporting failure.");
            }

            if (!Reporting.Contains((positionId, reportsToPositionId)))
            {
                Reporting.Add((positionId, reportsToPositionId));
            }

            return Task.CompletedTask;
        }

        public Task CompensateAsync(
            string organizationId,
            IReadOnlyList<TemplateProvisionedRecord> created,
            string actorPrincipalId,
            CancellationToken cancellationToken)
        {
            var ids = created.Select(item => item.RecordId).ToHashSet(StringComparer.Ordinal);
            Stored.RemoveAll(item =>
                item.OrganizationId == organizationId && ids.Contains(item.Record.RecordId));
            Compensated = true;
            return Task.CompletedTask;
        }
    }

    private sealed class TemplateDb : IDisposable
    {
        public TemplateDb(
            string path,
            string organizationId,
            FakeWorkforceTarget? target = null,
            FakeReferenceDirectory? references = null)
        {
            Path = path;
            OrganizationId = organizationId;
            Target = target ?? new FakeWorkforceTarget();
            References = references ?? new FakeReferenceDirectory();
            Db = OrganizationModuleDatabase.CreateDbContext(path);
            Db.UseScope(DataScope.ForOrganization(organizationId));
            UnitRepository = new OrganizationStructureRepository(Db);
            Units = new OrganizationUnitService(UnitRepository);
            GovernanceRepository = new OrganizationGovernanceRepository(Db);
            Governance = new OrganizationGovernanceService(
                GovernanceRepository,
                new FakeWorkforceDirectory());
            Templates = new OrganizationTemplateRepository(Db);
            TemplateService = new OrganizationTemplateService(
                Templates,
                References,
                new FixedClock(Now));
            Instantiation = new OrganizationTemplateInstantiationService(
                Templates,
                Units,
                Governance,
                Target,
                References,
                new FixedClock(Now));
            Adoption = new OrganizationTemplateAdoptionService(
                Templates,
                Units,
                Governance,
                Target,
                References,
                new FixedClock(Now));
        }

        public string Path { get; }

        public string OrganizationId { get; }

        public OrganizationDbContext Db { get; }

        public OrganizationStructureRepository UnitRepository { get; }

        public OrganizationUnitService Units { get; }

        public OrganizationGovernanceRepository GovernanceRepository { get; }

        public OrganizationGovernanceService Governance { get; }

        public OrganizationTemplateRepository Templates { get; }

        public OrganizationTemplateService TemplateService { get; }

        public OrganizationTemplateInstantiationService Instantiation { get; }

        public OrganizationTemplateAdoptionService Adoption { get; }

        public FakeWorkforceTarget Target { get; }

        public FakeReferenceDirectory References { get; }

        public void Dispose() => Db.Dispose();
    }

    private static OrganizationTemplateContent Content(
        IReadOnlyList<TemplateUnitDefinition> units,
        IReadOnlyList<TemplateJobDefinition>? jobs = null,
        IReadOnlyList<TemplatePositionDefinition>? positions = null,
        IReadOnlyList<TemplateRoleDefinition>? roles = null,
        IReadOnlyList<TemplateResponsibilityDefinition>? responsibilities = null,
        IReadOnlyList<TemplateUnitResponsibilityLink>? unitResponsibilities = null,
        IReadOnlyList<TemplatePositionResponsibilityLink>? positionResponsibilities = null,
        IReadOnlyList<TemplateRoleResponsibilityLink>? roleResponsibilities = null,
        IReadOnlyList<TemplateWorkforceRequirement>? requirements = null,
        IReadOnlyList<TemplateWorkflowAssociation>? workflows = null) =>
        new(
            units,
            jobs ?? [],
            positions ?? [],
            roles ?? [],
            responsibilities ?? [],
            unitResponsibilities ?? [],
            positionResponsibilities ?? [],
            roleResponsibilities ?? [],
            requirements ?? [],
            [],
            workflows ?? [],
            []);

    private static async Task<(
        OrganizationTemplateRecord Template,
        OrganizationTemplateVersionRecord Version)> PublishTemplateAsync(
        TemplateDb db,
        OrganizationTemplateContent content,
        string? key = null)
    {
        var template = await db.TemplateService.CreateTemplateAsync(
            new OrganizationTemplateCreate(
                db.OrganizationId,
                key ?? "tpl_" + Guid.NewGuid().ToString("N")[..10],
                "Template",
                "Test template",
                OrganizationTemplateVisibilities.Private,
                "user_owner"),
            CancellationToken.None);
        var version = await db.TemplateService.CreateVersionAsync(
            new OrganizationTemplateCreateVersion(
                template.TemplateId,
                "Initial version",
                "user_owner"),
            CancellationToken.None);
        await db.TemplateService.UpdateDraftContentAsync(
            new OrganizationTemplateDraftUpdate(
                version.TemplateVersionId,
                content,
                "user_owner"),
            CancellationToken.None);
        var published = await db.TemplateService.PublishVersionAsync(
            new OrganizationTemplatePublish(
                version.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        return (template, published);
    }

    private static async Task<OrganizationTemplateVersionRecord> PublishNextVersionAsync(
        TemplateDb db,
        string templateId,
        OrganizationTemplateContent content)
    {
        var draft = await db.TemplateService.CreateVersionAsync(
            new OrganizationTemplateCreateVersion(templateId, "Next version", "user_owner"),
            CancellationToken.None);
        await db.TemplateService.UpdateDraftContentAsync(
            new OrganizationTemplateDraftUpdate(
                draft.TemplateVersionId,
                content,
                "user_owner"),
            CancellationToken.None);
        return await db.TemplateService.PublishVersionAsync(
            new OrganizationTemplatePublish(draft.TemplateVersionId, "user_owner"),
            CancellationToken.None);
    }

    [Fact]
    public async Task Schema_enforces_same_version_foreign_keys_uniqueness_and_published_immutability()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-schema");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");

        Execute(
            path,
            """
            PRAGMA foreign_keys = ON;
            INSERT INTO organization_templates (
                template_id, owner_organization_id, key, name, visibility, status,
                latest_published_version_no, created_at, updated_at, row_version)
            VALUES ('tpl_1', 'org_alpha', 'ops', 'Operations', 'private', 'active', 0,
                '2026-12-30T10:00:00.0000000+00:00', '2026-12-30T10:00:00.0000000+00:00', 1);
            INSERT INTO organization_template_versions (
                template_version_id, template_id, version_no, status, created_at, row_version)
            VALUES ('ver_1', 'tpl_1', 1, 'draft',
                '2026-12-30T10:00:00.0000000+00:00', 1);
            INSERT INTO organization_template_versions (
                template_version_id, template_id, version_no, status, created_at, row_version)
            VALUES ('ver_2', 'tpl_1', 2, 'draft',
                '2026-12-30T10:00:00.0000000+00:00', 1);
            """);

        Assert.Throws<SqliteException>(() => Execute(
            path,
            """
            INSERT INTO organization_templates (
                template_id, owner_organization_id, key, name, visibility, status,
                latest_published_version_no, created_at, updated_at, row_version)
            VALUES ('tpl_2', 'org_alpha', 'ops', 'Duplicate', 'private', 'active', 0,
                '2026-12-30T10:00:00.0000000+00:00', '2026-12-30T10:00:00.0000000+00:00', 1);
            """));

        Assert.Throws<SqliteException>(() => Execute(
            path,
            """
            INSERT INTO organization_templates (
                template_id, owner_organization_id, key, name, visibility, status,
                latest_published_version_no, created_at, updated_at, row_version)
            VALUES ('tpl_platform_owned', 'org_alpha', 'bad_platform', 'Bad platform', 'platform', 'active', 0,
                '2026-12-30T10:00:00.0000000+00:00', '2026-12-30T10:00:00.0000000+00:00', 1);
            """));

        Assert.Throws<SqliteException>(() => Execute(
            path,
            """
            INSERT INTO organization_templates (
                template_id, owner_organization_id, key, name, visibility, status,
                latest_published_version_no, created_at, updated_at, row_version)
            VALUES ('tpl_private_orphan', NULL, 'bad_private', 'Bad private', 'private', 'active', 0,
                '2026-12-30T10:00:00.0000000+00:00', '2026-12-30T10:00:00.0000000+00:00', 1);
            """));

        Execute(
            path,
            """
            INSERT INTO template_unit_definitions (
                template_unit_def_id, template_version_id, element_key, name, unit_type,
                sort_order, is_required)
            VALUES ('unit_1', 'ver_1', 'ops', 'Operations', 'department', 0, 1);
            INSERT INTO template_unit_definitions (
                template_unit_def_id, template_version_id, parent_template_unit_def_id,
                element_key, name, unit_type, sort_order, is_required)
            VALUES ('unit_2', 'ver_1', 'unit_1', 'team', 'Team', 'team', 1, 0);
            INSERT INTO template_unit_definitions (
                template_unit_def_id, template_version_id, element_key, name, unit_type,
                sort_order, is_required)
            VALUES ('unit_draft', 'ver_2', 'draft_unit', 'Draft Unit', 'team', 0, 0);
            """);

        Assert.Throws<SqliteException>(() => Execute(
            path,
            """
            INSERT INTO template_unit_definitions (
                template_unit_def_id, template_version_id, parent_template_unit_def_id,
                element_key, name, unit_type, sort_order, is_required)
            VALUES ('unit_bad', 'ver_2', 'unit_1', 'bad', 'Bad', 'team', 1, 0);
            """));

        Assert.Throws<SqliteException>(() => Execute(
            path,
            """
            INSERT INTO template_unit_definitions (
                template_unit_def_id, template_version_id, element_key, name, unit_type,
                sort_order, is_required)
            VALUES ('unit_dup', 'ver_1', 'ops', 'Duplicate', 'team', 2, 0);
            """));

        Execute(
            path,
            """
            UPDATE organization_template_versions
            SET status = 'published',
                content_hash = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa',
                published_at = '2026-12-30T10:00:00.0000000+00:00',
                published_by_principal_id = 'user_owner'
            WHERE template_version_id = 'ver_1';
            """);
        Assert.Throws<SqliteException>(() => Execute(
            path,
            "UPDATE template_unit_definitions SET name = 'Changed' WHERE template_unit_def_id = 'unit_1';"));
        Assert.Throws<SqliteException>(() => Execute(
            path,
            "DELETE FROM template_unit_definitions WHERE template_unit_def_id = 'unit_1';"));
        Assert.Throws<SqliteException>(() => Execute(
            path,
            "UPDATE organization_template_versions SET content_hash = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb' WHERE template_version_id = 'ver_1';"));
        Assert.Throws<SqliteException>(() => Execute(
            path,
            "DELETE FROM organization_template_versions WHERE template_version_id = 'ver_1';"));

        // Draft rows remain deletable.
        Execute(
            path,
            "DELETE FROM template_unit_definitions WHERE template_unit_def_id = 'unit_draft';");

        // Instantiated rows have no live foreign key into template tables.
        foreach (var table in new[]
                 {
                     "organization_units", "organizational_roles", "responsibility_definitions",
                     "positions",
                 })
        {
            var sql = Scalar(
                path,
                $"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{table}';") ?? string.Empty;
            Assert.DoesNotContain("REFERENCES template_", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "REFERENCES organization_template",
                sql,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Authoring_validation_publish_draft_copy_export_and_import_work()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-authoring");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var content = Content(
            [
                new("ops", null, "Operations", "department", 0, true),
                new("team", "ops", "Team", "team", 1, false),
            ],
            [
                new(
                    "job_lead",
                    "Lead Engineer",
                    "Senior",
                    "Leads delivery",
                    "Degree",
                    [new(0, "Own delivery")]),
            ],
            [
                new("pos_lead", "team", "job_lead", "Team Lead", 2, null, true),
            ],
            [
                new(
                    "role_lead",
                    "Team lead",
                    "unit",
                    "Leads a team",
                    [new("purchase.approve", "{\"limit\":500}")]),
            ],
            [new("resp_delivery", "Deliver work", "Deliver work", "operational")],
            [new("team", "resp_delivery")],
            [new("pos_lead", "resp_delivery")],
            [new("role_lead", "resp_delivery")],
            [
                new("req_lead", "pos_lead", "human", 1, 2, "Engineering"),
            ],
            [new("wf-intake", "team", "pos_lead", "role_lead")]);

        using var db = new TemplateDb(path, "org_alpha");
        var (template, published) = await PublishTemplateAsync(db, content, "ops_template");
        Assert.Equal(OrganizationTemplateVersionStatuses.Published, published.Status);
        Assert.NotNull(published.ContentHash);
        Assert.Equal(64, published.ContentHash!.Length);

        var validation = await db.TemplateService.ValidateVersionAsync(
            published.TemplateVersionId,
            "org_alpha",
            CancellationToken.None);
        Assert.True(validation.Valid);
        Assert.Equal(published.ContentHash, validation.ContentHash);

        var loaded = await db.TemplateService.GetTemplateAsync(
            template.TemplateId,
            CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.LatestPublishedVersionNo);

        var immutable = await Assert.ThrowsAsync<OrganizationConflictException>(
            () => db.TemplateService.UpdateDraftContentAsync(
                new OrganizationTemplateDraftUpdate(
                    published.TemplateVersionId,
                    OrganizationTemplateContent.Empty,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(OrganizationTemplateErrorCodes.VersionImmutable, immutable.Code);
        var unchanged = await db.TemplateService.GetContentAsync(
            published.TemplateVersionId,
            CancellationToken.None);
        Assert.Equal(2, unchanged.Units.Count);
        Assert.Equal(2, unchanged.Positions.Single().Headcount);

        var draft = await db.TemplateService.CreateDraftFromPublishedAsync(
            new OrganizationTemplateDraftFromPublished(
                published.TemplateVersionId,
                "Second version",
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(2, draft.VersionNo);
        var copied = await db.TemplateService.GetContentAsync(
            draft.TemplateVersionId,
            CancellationToken.None);
        Assert.Equal(2, copied.Units.Count);

        var ruleErrors = OrganizationTemplateRules.ValidateContent(Content(
            [new("unit_bad", null, "Unit", "team", 0, false)],
            [new("job_bad", "Job", null, null, null, [])],
            [new("pos_bad", "missing_unit", "missing_job", null, 0, null, false)],
            [],
            [],
            [],
            [],
            [],
            [new("req_bad", "pos_bad", "human", 3, 1, null)]));
        Assert.Contains(ruleErrors, item => item.Field == "positions.unitElementKey");
        Assert.Contains(ruleErrors, item => item.Field == "positions.jobElementKey");
        Assert.Contains(ruleErrors, item => item.Field == "positions.headcount");
        Assert.Contains(ruleErrors, item => item.Field == "workforceRequirements.counts");
        var invalidContent = Content(
            [
                new("cycle_a", "cycle_b", "Cycle A", "team", 0, false),
                new("cycle_b", "cycle_a", "Cycle B", "team", 1, false),
            ],
            [new("job_bad", "Job", null, null, null, [])],
            [new("pos_bad", "cycle_a", "job_bad", null, 1, null, false)],
            [],
            [],
            [],
            [],
            [],
            [],
            [new("missing-workflow", null, null, null)]);
        await db.TemplateService.UpdateDraftContentAsync(
            new OrganizationTemplateDraftUpdate(
                draft.TemplateVersionId,
                invalidContent,
                "user_owner"),
            CancellationToken.None);
        var invalidValidation = await db.TemplateService.ValidateVersionAsync(
            draft.TemplateVersionId,
            "org_alpha",
            CancellationToken.None);
        Assert.False(invalidValidation.Valid);
        Assert.Contains(invalidValidation.Errors, item => item.Field == "units.parentElementKey");
        Assert.Contains(
            invalidValidation.Errors,
            item => item.Field == "workflowAssociations.workflowPackageKey");

        var rejected = await Assert.ThrowsAsync<OrganizationTemplateValidationException>(
            () => db.TemplateService.PublishVersionAsync(
                new OrganizationTemplatePublish(
                    draft.TemplateVersionId,
                    "user_owner"),
                CancellationToken.None));
        Assert.Contains(rejected.Errors, item => item.Field == "units.parentElementKey");
        var stillDraft = await db.TemplateService.GetVersionAsync(
            draft.TemplateVersionId,
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateVersionStatuses.Draft, stillDraft!.Status);
        Assert.Null(stillDraft.ContentHash);

        var deleted = await db.TemplateService.CreateVersionAsync(
            new OrganizationTemplateCreateVersion(
                template.TemplateId,
                "To delete",
                "user_owner"),
            CancellationToken.None);
        await db.TemplateService.UpdateDraftContentAsync(
            new OrganizationTemplateDraftUpdate(
                deleted.TemplateVersionId,
                OrganizationTemplateContent.Empty,
                "user_owner"),
            CancellationToken.None);
        await db.TemplateService.DeleteDraftVersionAsync(
            new OrganizationTemplateVersionDelete(
                deleted.TemplateVersionId,
                deleted.RowVersion,
                "user_owner"),
            CancellationToken.None);
        var versions = await db.TemplateService.ListVersionsAsync(
            template.TemplateId,
            CancellationToken.None);
        Assert.DoesNotContain(versions, item => item.TemplateVersionId == deleted.TemplateVersionId);
        Assert.Equal(
            "0",
            Scalar(
                path,
                $"SELECT COUNT(*) FROM template_unit_definitions WHERE template_version_id = '{deleted.TemplateVersionId}';"));

        var exported = await db.TemplateService.ExportVersionAsync(
            published.TemplateVersionId,
            CancellationToken.None);
        Assert.Equal(published.ContentHash, exported.ContentHash);

        // Publishing a new version changes no organization rows.
        var unitsBefore = await db.Units.ListAsync("org_alpha", true, CancellationToken.None);
        var rolesBefore = await db.Governance.ListRolesAsync(
            "org_alpha",
            true,
            CancellationToken.None);
        var responsibilitiesBefore = await db.Governance.ListResponsibilitiesAsync(
            "org_alpha",
            true,
            CancellationToken.None);
        await PublishNextVersionAsync(db, template.TemplateId, content);
        Assert.Equal(
            unitsBefore.Count,
            (await db.Units.ListAsync("org_alpha", true, CancellationToken.None)).Count);
        Assert.Equal(
            rolesBefore.Count,
            (await db.Governance.ListRolesAsync("org_alpha", true, CancellationToken.None)).Count);
        Assert.Equal(
            responsibilitiesBefore.Count,
            (await db.Governance.ListResponsibilitiesAsync("org_alpha", true, CancellationToken.None)).Count);

        var imported = await db.TemplateService.ImportVersionAsync(
            new OrganizationTemplateImport(
                "org_alpha",
                "tpl_imported",
                "imported_template",
                "Imported template",
                null,
                OrganizationTemplateVisibilities.Private,
                1,
                "Imported",
                exported.ContentHash,
                exported.Content,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateVersionStatuses.Published, imported.Status);
        Assert.Equal(exported.ContentHash, imported.ContentHash);
        var importedValidation = await db.TemplateService.ValidateVersionAsync(
            imported.TemplateVersionId,
            "org_alpha",
            CancellationToken.None);
        Assert.True(importedValidation.Valid);
        Assert.Equal(exported.ContentHash, importedValidation.ContentHash);
    }

    [Fact]
    public async Task Import_rejects_tenant_platform_visibility_and_platform_list_ignores_misclassified_rows()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-platform-visibility");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        using var db = new TemplateDb(path, "org_alpha");
        var content = Content(
            [new("ops", null, "Operations", "department", 0, true)]);
        var (_, version) = await PublishTemplateAsync(db, content);
        var exported = await db.TemplateService.ExportVersionAsync(
            version.TemplateVersionId,
            CancellationToken.None);

        var error = await Assert.ThrowsAsync<OrganizationTemplateValidationException>(() =>
            db.TemplateService.ImportVersionAsync(
                new OrganizationTemplateImport(
                    "org_alpha",
                    "tpl_platform_import",
                    "platform_import",
                    "Platform import",
                    null,
                    OrganizationTemplateVisibilities.Platform,
                    1,
                    "Import",
                    exported.ContentHash,
                    exported.Content,
                    "user_owner"),
                CancellationToken.None));
        Assert.Contains(error.Errors, item => item.Field == "visibility");

        Execute(
            path,
            """
            PRAGMA ignore_check_constraints = ON;
            INSERT INTO organization_templates (
                template_id, owner_organization_id, key, name, visibility, status,
                latest_published_version_no, created_at, updated_at, row_version)
            VALUES ('tpl_poison_platform', 'org_alpha', 'poison_platform', 'Poison platform', 'platform', 'active', 0,
                '2026-12-30T10:00:00.0000000+00:00', '2026-12-30T10:00:00.0000000+00:00', 1);
            """);

        var platformTemplates = await db.TemplateService.ListTemplatesAsync(
            null,
            false,
            CancellationToken.None);
        Assert.DoesNotContain(
            platformTemplates,
            item => item.TemplateId == "tpl_poison_platform");
        Assert.All(platformTemplates, item => Assert.Null(item.OwnerOrganizationId));
    }

    [Fact]
    public async Task Instantiation_creates_real_rows_with_provenance_and_rejects_reruns()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-instantiate");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var content = Content(
            [
                new("ops", null, "Operations", "department", 0, true),
                new("team", "ops", "Team", "team", 1, false),
            ],
            [new("job_lead", "Lead Engineer", "Senior", null, null, [new(0, "Own delivery")])],
            [new("pos_lead", "team", "job_lead", "Team Lead", 1, null, true)],
            [new("role_lead", "Team lead", "unit", null, [new("purchase.approve", null)])],
            [new("resp_delivery", "Deliver work", null, "operational")],
            [new("team", "resp_delivery")],
            [new("pos_lead", "resp_delivery")],
            [new("role_lead", "resp_delivery")],
            [new("req_lead", "pos_lead", "human", 1, 2, "Engineering")]);

        using var db = new TemplateDb(path, "org_alpha");
        _ = await db.Governance.CreateAuthorityAsync(
            new ApprovalAuthorityCreate(
                "org_alpha",
                "purchase.approve",
                "Approve purchase",
                null,
                "business-action",
                true,
                false,
                "user_owner"),
            CancellationToken.None);
        var (_, published) = await PublishTemplateAsync(db, content);
        var request = new TemplateInstantiationRequest(
            "org_alpha",
            published.TemplateVersionId,
            null,
            OrganizationTemplateInstantiationModes.Initial,
            new DateOnly(2026, 12, 30),
            "user_owner");
        var preview = await db.Instantiation.PreviewAsync(request, CancellationToken.None);
        Assert.True(preview.CanApply);
        Assert.Equal(2, preview.Planned.Count(item => item.Kind == "unit"));
        Assert.Contains(preview.Planned, item => item.Kind == "staffing_need");
        Assert.Contains(preview.Planned, item => item.Kind == "position");

        var result = await db.Instantiation.ApplyAsync(request, CancellationToken.None);
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Applied, result.Instantiation.Status);
        Assert.Contains(result.Created, item => item.Kind == "unit" && item.ElementKey == "ops");
        Assert.Contains(result.Created, item => item.Kind == "unit" && item.ElementKey == "team");
        Assert.Contains(result.Created, item => item.Kind == "role");
        Assert.Contains(result.Created, item => item.Kind == "responsibility");
        Assert.Contains(result.Created, item => item.Kind == "position");
        Assert.Single(result.StaffingNeeds);
        Assert.NotNull(result.Instantiation.SummaryJson);
        Assert.Contains("\"unit\"", result.Instantiation.SummaryJson!);

        var units = await db.Units.ListAsync("org_alpha", true, CancellationToken.None);
        Assert.Equal(2, units.Count);
        var ops = units.Single(item => item.SourceTemplateElementKey == "ops");
        var team = units.Single(item => item.SourceTemplateElementKey == "team");
        Assert.Equal(published.TemplateVersionId, ops.SourceTemplateVersionId);
        Assert.Equal(published.TemplateVersionId, team.SourceTemplateVersionId);
        Assert.Equal(ops.UnitId, team.ParentUnitId);
        Assert.Equal("team", team.Code);

        var roles = await db.Governance.ListRolesAsync("org_alpha", true, CancellationToken.None);
        var role = Assert.Single(roles);
        Assert.Equal(published.TemplateVersionId, role.SourceTemplateVersionId);
        Assert.Equal("role_lead", role.SourceTemplateElementKey);
        var authorities = await db.Governance.ListRoleAuthoritiesAsync(
            "org_alpha",
            role.OrgRoleId,
            CancellationToken.None);
        Assert.Single(authorities);
        var responsibilities = await db.Governance.ListResponsibilitiesAsync(
            "org_alpha",
            true,
            CancellationToken.None);
        var responsibility = Assert.Single(responsibilities);
        var roleResponsibilities = await db.Governance.ListRoleResponsibilitiesAsync(
            "org_alpha",
            role.OrgRoleId,
            CancellationToken.None);
        Assert.Single(roleResponsibilities);
        Assert.Equal(responsibility.ResponsibilityId, roleResponsibilities[0].ResponsibilityId);
        Assert.Contains(
            db.Target.Stored,
            item => item.Record.Kind == "job_definition"
                && item.Record.ElementKey == "job_lead"
                && item.Record.RelatedRecordId is not null);
        Assert.Contains(
            db.Target.Stored,
            item => item.Record.Kind == "position"
                && item.Record.ElementKey == "pos_lead");

        var rerunPreview = await db.Instantiation.PreviewAsync(request, CancellationToken.None);
        Assert.False(rerunPreview.CanApply);
        Assert.NotEmpty(rerunPreview.Conflicts);
        var rerun = await Assert.ThrowsAsync<OrganizationConflictException>(
            () => db.Instantiation.ApplyAsync(request, CancellationToken.None));
        Assert.Equal(OrganizationTemplateErrorCodes.InstantiationConflict, rerun.Code);
        Assert.Equal(
            2,
            (await db.Units.ListAsync("org_alpha", true, CancellationToken.None)).Count);
        var rejected = await db.Templates.ListInstantiationsAsync(
            "org_alpha",
            published.TemplateVersionId,
            CancellationToken.None);
        Assert.Contains(
            rejected,
            item => item.Status == OrganizationTemplateInstantiationStatuses.Rejected);
    }

    [Fact]
    public async Task Instantiation_failure_records_failed_run_and_compensates_created_rows()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-compensation");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var content = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            [new("job_lead", "Lead Engineer", null, null, null, [])],
            [new("pos_lead", "ops", "job_lead", null, 1, null, true)],
            [new("role_lead", "Team lead", "unit", null, [])],
            [new("resp_delivery", "Deliver work", null, "operational")]);

        using var db = new TemplateDb(path, "org_alpha");
        var (_, published) = await PublishTemplateAsync(db, content);
        db.Target.FailOnPosition = true;
        var request = new TemplateInstantiationRequest(
            "org_alpha",
            published.TemplateVersionId,
            null,
            OrganizationTemplateInstantiationModes.Initial,
            new DateOnly(2026, 12, 30),
            "user_owner");
        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.Instantiation.ApplyAsync(request, CancellationToken.None));

        var instantiations = await db.Templates.ListInstantiationsAsync(
            "org_alpha",
            published.TemplateVersionId,
            CancellationToken.None);
        var failed = Assert.Single(instantiations);
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Failed, failed.Status);
        Assert.NotNull(failed.SummaryJson);
        Assert.Contains("Simulated workforce failure", failed.SummaryJson!);
        Assert.True(db.Target.Compensated);

        var units = await db.Units.ListAsync("org_alpha", true, CancellationToken.None);
        Assert.NotEmpty(units);
        Assert.All(units, item => Assert.Equal(OrganizationUnitStatuses.Archived, item.Status));
        var roles = await db.Governance.ListRolesAsync("org_alpha", true, CancellationToken.None);
        Assert.All(roles, item => Assert.Equal(GovernanceStatuses.Archived, item.Status));
        var responsibilities = await db.Governance.ListResponsibilitiesAsync(
            "org_alpha",
            true,
            CancellationToken.None);
        Assert.All(
            responsibilities,
            item => Assert.Equal(GovernanceStatuses.Archived, item.Status));
        Assert.Empty(db.Target.Stored);
    }

    [Fact]
    public async Task Instantiation_assigns_unit_responsibilities_without_workforce_elements()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-unit-responsibility");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var content = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            responsibilities: [new("resp_ops", "Run operations", null, "operational")],
            unitResponsibilities: [new("ops", "resp_ops")]);

        using var db = new TemplateDb(path, "org_alpha");
        var (_, published) = await PublishTemplateAsync(db, content);
        var result = await db.Instantiation.ApplyAsync(
            new TemplateInstantiationRequest(
                "org_alpha",
                published.TemplateVersionId,
                null,
                OrganizationTemplateInstantiationModes.Initial,
                new DateOnly(2026, 12, 30),
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Applied, result.Instantiation.Status);
        Assert.Contains(result.Created, item => item.Kind == "unit_responsibility");
        var unit = Assert.Single(await db.Units.ListAsync("org_alpha", true, CancellationToken.None));
        var responsibility = Assert.Single(await db.Governance.ListResponsibilitiesAsync(
            "org_alpha",
            true,
            CancellationToken.None));
        var assignment = Assert.Single(await db.Governance.ListResponsibilityAssignmentsAsync(
            "org_alpha",
            ResponsibilityTargetKinds.Unit,
            unit.UnitId,
            false,
            CancellationToken.None));
        Assert.Equal(responsibility.ResponsibilityId, assignment.ResponsibilityId);
        Assert.Empty(db.Target.Stored);
    }

    [Fact]
    public async Task Proposal_apply_versions_jobs_positions_and_responsibilities_and_resumes_after_failure()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-proposal-update");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var versionOneContent = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            [new("job_lead", "Lead Engineer", "Senior", null, null, [new(0, "Own delivery")])],
            [
                new("pos_lead", "ops", "job_lead", "Team Lead", 1, null, true),
                new("pos_member", "ops", "job_lead", "Engineer", 1, "pos_lead", false),
            ],
            responsibilities: [
                new("resp_delivery", "Deliver work", null, "operational"),
                new("resp_lead", "Lead work", null, "operational"),
            ],
            unitResponsibilities: [new("ops", "resp_delivery")],
            positionResponsibilities: [new("pos_lead", "resp_lead")]);

        using var db = new TemplateDb(path, "org_alpha");
        var (template, versionOne) = await PublishTemplateAsync(db, versionOneContent);
        var adoption = await db.Adoption.AdoptAsync(
            new TemplateAdoptionCreate("org_alpha", versionOne.TemplateVersionId, "user_owner"),
            CancellationToken.None);
        var initial = await db.Instantiation.ApplyAsync(
            new TemplateInstantiationRequest(
                "org_alpha",
                versionOne.TemplateVersionId,
                adoption.AdoptionId,
                OrganizationTemplateInstantiationModes.Initial,
                new DateOnly(2026, 12, 30),
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Applied, initial.Instantiation.Status);
        var initialJob = db.Target.Stored
            .Single(item => item.Record.Kind == "job_definition"
                && item.Record.ElementKey == "job_lead")
            .Record;
        var initialResponsibilities = await db.Governance.ListResponsibilitiesAsync(
            "org_alpha",
            true,
            CancellationToken.None);
        var initialResponsibility = Assert.Single(initialResponsibilities, item =>
            item.SourceTemplateElementKey == "resp_delivery");
        var initialLeadPositionId = db.Target.Stored
            .Single(item => item.Record.Kind == "position"
                && item.Record.ElementKey == "pos_lead")
            .Record.RecordId;
        var opsUnit = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.SourceTemplateElementKey == "ops");

        var versionTwoContent = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            [new("job_lead", "Lead Engineer Updated", "Staff", null, null,
                [new(0, "Own delivery"), new(1, "Mentor team")])],
            [
                new("pos_lead", "ops", "job_lead", "Senior Team Lead", 2, null, true),
                new("pos_member", "ops", "job_lead", "Engineer", 1, "pos_lead", false),
                new("pos_second", "ops", "job_lead", "Second Engineer", 1, "pos_lead", false),
            ],
            responsibilities: [
                new("resp_delivery", "Deliver work safely", null, "technical"),
                new("resp_lead", "Lead work", null, "operational"),
            ],
            unitResponsibilities: [new("ops", "resp_delivery")],
            positionResponsibilities: [
                new("pos_lead", "resp_lead"),
                new("pos_second", "resp_delivery"),
            ]);
        var versionTwo = await PublishNextVersionAsync(db, template.TemplateId, versionTwoContent);
        var proposal = await db.Adoption.CreateProposalAsync(
            new TemplateUpdateProposalCreate(
                "org_alpha",
                adoption.AdoptionId,
                versionTwo.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        var preview = await db.Adoption.PreviewProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        Assert.Contains(preview.Diff, item => item.Kind == "job" && item.Change == "changed");
        Assert.Contains(preview.Diff, item => item.Kind == "position" && item.Change == "changed");
        Assert.Contains(preview.Diff, item => item.Kind == "position" && item.Change == "added");
        Assert.Contains(preview.Diff, item => item.Kind == "responsibility" && item.Change == "changed");
        var approved = await db.Adoption.ApproveProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                preview.Proposal.RowVersion,
                "user_owner"),
            CancellationToken.None);

        db.Target.FailOnReporting = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Adoption.ApplyProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                approved.RowVersion,
                "user_owner"),
            CancellationToken.None));
        var failed = Assert.Single(await db.Templates.ListInstantiationsAsync(
            "org_alpha",
            versionTwo.TemplateVersionId,
            CancellationToken.None));
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Failed, failed.Status);
        Assert.Contains(proposal.ProposalId, failed.SummaryJson!);

        db.Target.FailOnReporting = false;
        var applied = await db.Adoption.ApplyProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                approved.RowVersion,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Applied, applied.Proposal.Status);
        Assert.Equal(
            OrganizationTemplateInstantiationStatuses.Applied,
            applied.Instantiation.Instantiation.Status);
        Assert.Single(await db.Templates.ListInstantiationsAsync(
            "org_alpha",
            versionTwo.TemplateVersionId,
            CancellationToken.None));

        var jobVersion = Assert.Single(db.Target.JobVersions);
        Assert.Equal("job_lead", jobVersion.ElementKey);
        Assert.Equal(initialJob.RecordId, jobVersion.JobDefinitionId);
        var positionUpdate = Assert.Single(db.Target.PositionUpdates, item =>
            item.ElementKey == "pos_lead");
        Assert.Equal("Senior Team Lead", positionUpdate.TitleOverride);
        Assert.Equal(2, positionUpdate.Headcount);
        var memberUpdate = Assert.Single(db.Target.PositionUpdates, item =>
            item.ElementKey == "pos_member");
        Assert.Equal(positionUpdate.JobVersionId, memberUpdate.JobVersionId);
        var provisioned = await db.Target.ListProvisionedAsync(
            "org_alpha",
            null,
            CancellationToken.None);
        var addedPosition = Assert.Single(provisioned, item =>
            item.Kind == "position" && item.ElementKey == "pos_second");
        var memberPosition = Assert.Single(provisioned, item =>
            item.Kind == "position" && item.ElementKey == "pos_member");
        Assert.Contains(db.Target.Reporting, item =>
            item.PositionId == addedPosition.RecordId
            && item.ReportsToPositionId == positionUpdate.PositionId);
        Assert.Contains(db.Target.Reporting, item =>
            item.PositionId == memberPosition.RecordId
            && item.ReportsToPositionId == positionUpdate.PositionId);
        Assert.Equal("pos_second", provisioned
            .Single(item => item.Kind == "position" && item.RecordId == addedPosition.RecordId)
            .ElementKey);

        var responsibilities = await db.Governance.ListResponsibilitiesAsync(
            "org_alpha",
            true,
            CancellationToken.None);
        var activeResponsibility = Assert.Single(responsibilities, item =>
            item.Status == GovernanceStatuses.Active
            && item.SourceTemplateElementKey == "resp_delivery");
        Assert.Equal("Deliver work safely", activeResponsibility.Title);
        Assert.Equal(versionTwo.TemplateVersionId, activeResponsibility.SourceTemplateVersionId);
        Assert.Contains(responsibilities, item =>
            item.ResponsibilityId == initialResponsibility.ResponsibilityId
            && item.Status == GovernanceStatuses.Archived);
        var unitAssignments = await db.Governance.ListResponsibilityAssignmentsAsync(
            "org_alpha",
            ResponsibilityTargetKinds.Unit,
            opsUnit.UnitId,
            false,
            CancellationToken.None);
        Assert.Single(unitAssignments, item =>
            item.ResponsibilityId == activeResponsibility.ResponsibilityId);
        Assert.DoesNotContain(unitAssignments, item =>
            item.ResponsibilityId == initialResponsibility.ResponsibilityId);
        var activeLeadResponsibility = Assert.Single(responsibilities, item =>
            item.Status == GovernanceStatuses.Active
            && item.SourceTemplateElementKey == "resp_lead");
        var oldLeadAssignments = await db.Governance.ListResponsibilityAssignmentsAsync(
            "org_alpha",
            ResponsibilityTargetKinds.Position,
            initialLeadPositionId,
            false,
            CancellationToken.None);
        Assert.Empty(oldLeadAssignments);
        var newLeadAssignments = await db.Governance.ListResponsibilityAssignmentsAsync(
            "org_alpha",
            ResponsibilityTargetKinds.Position,
            positionUpdate.PositionId,
            false,
            CancellationToken.None);
        Assert.Single(newLeadAssignments, item =>
            item.ResponsibilityId == activeLeadResponsibility.ResponsibilityId);
        var positionAssignments = await db.Governance.ListResponsibilityAssignmentsAsync(
            "org_alpha",
            ResponsibilityTargetKinds.Position,
            addedPosition.RecordId,
            false,
            CancellationToken.None);
        Assert.Single(positionAssignments, item =>
            item.ResponsibilityId == activeResponsibility.ResponsibilityId);
    }

    [Fact]
    public async Task Proposal_resume_becomes_stale_after_external_edit_following_failure()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-proposal-stale-resume");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var versionOneContent = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            [new("job_lead", "Lead Engineer", "Senior", null, null, [new(0, "Own delivery")])],
            [
                new("pos_lead", "ops", "job_lead", "Team Lead", 1, null, true),
                new("pos_member", "ops", "job_lead", "Engineer", 1, "pos_lead", false),
            ]);
        using var db = new TemplateDb(path, "org_alpha");
        var (template, versionOne) = await PublishTemplateAsync(db, versionOneContent);
        var adoption = await db.Adoption.AdoptAsync(
            new TemplateAdoptionCreate("org_alpha", versionOne.TemplateVersionId, "user_owner"),
            CancellationToken.None);
        await db.Instantiation.ApplyAsync(
            new TemplateInstantiationRequest(
                "org_alpha",
                versionOne.TemplateVersionId,
                adoption.AdoptionId,
                OrganizationTemplateInstantiationModes.Initial,
                new DateOnly(2026, 12, 30),
                "user_owner"),
            CancellationToken.None);
        var versionTwoContent = Content(
            [new("ops", null, "Operations Updated", "department", 0, true)],
            [new("job_lead", "Lead Engineer", "Senior", null, null, [new(0, "Own delivery")])],
            [
                new("pos_lead", "ops", "job_lead", "Team Lead Updated", 1, null, true),
                new("pos_member", "ops", "job_lead", "Engineer", 1, "pos_lead", false),
            ]);
        var versionTwo = await PublishNextVersionAsync(db, template.TemplateId, versionTwoContent);
        var proposal = await db.Adoption.CreateProposalAsync(
            new TemplateUpdateProposalCreate(
                "org_alpha",
                adoption.AdoptionId,
                versionTwo.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        var preview = await db.Adoption.PreviewProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        var approved = await db.Adoption.ApproveProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                preview.Proposal.RowVersion,
                "user_owner"),
            CancellationToken.None);

        db.Target.FailOnReporting = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Adoption.ApplyProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                approved.RowVersion,
                "user_owner"),
            CancellationToken.None));

        var currentUnit = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.SourceTemplateElementKey == "ops");
        await db.Units.UpdateAsync(
            new OrganizationUnitUpdate(
                "org_alpha",
                currentUnit.UnitId,
                currentUnit.UnitType,
                "External Operations",
                currentUnit.Code,
                currentUnit.Description,
                currentUnit.EffectiveFrom.AddDays(30),
                "user_owner",
                currentUnit.RowVersion,
                "External edit"),
            CancellationToken.None);

        db.Target.FailOnReporting = false;
        var stale = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
            db.Adoption.ApplyProposalAsync(
                new TemplateUpdateProposalDecision(
                    "org_alpha",
                    proposal.ProposalId,
                    approved.RowVersion,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(OrganizationTemplateErrorCodes.ProposalStale, stale.Code);
        var stored = await db.Adoption.GetProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Stale, stored!.Status);
    }

    [Fact]
    public async Task Proposal_creation_requires_a_strictly_newer_template_version()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-proposal-version");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        using var db = new TemplateDb(path, "org_alpha");
        var (_, versionOne) = await PublishTemplateAsync(
            db,
            Content([new("ops", null, "Operations", "department", 0, true)]));
        var adoption = await db.Adoption.AdoptAsync(
            new TemplateAdoptionCreate("org_alpha", versionOne.TemplateVersionId, "user_owner"),
            CancellationToken.None);

        var rejected = await Assert.ThrowsAsync<OrganizationTemplateValidationException>(
            () => db.Adoption.CreateProposalAsync(
                new TemplateUpdateProposalCreate(
                    "org_alpha",
                    adoption.AdoptionId,
                    versionOne.TemplateVersionId,
                    "user_owner"),
                CancellationToken.None));
        Assert.Contains(rejected.Errors, item => item.Field == "toVersionId");
    }

    [Fact]
    public async Task Proposal_apply_job_only_change_versions_existing_position_to_new_job_version()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-job-only");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var position = new TemplatePositionDefinition(
            "pos_lead", "ops", "job_lead", "Team Lead", 1, null, true);
        var versionOneContent = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            [new("job_lead", "Lead Engineer", "Senior", null, null, [new(0, "Own delivery")])],
            [position]);

        using var db = new TemplateDb(path, "org_alpha");
        var (template, versionOne) = await PublishTemplateAsync(db, versionOneContent);
        var adoption = await db.Adoption.AdoptAsync(
            new TemplateAdoptionCreate("org_alpha", versionOne.TemplateVersionId, "user_owner"),
            CancellationToken.None);
        var initial = await db.Instantiation.ApplyAsync(
            new TemplateInstantiationRequest(
                "org_alpha",
                versionOne.TemplateVersionId,
                adoption.AdoptionId,
                OrganizationTemplateInstantiationModes.Initial,
                new DateOnly(2026, 12, 30),
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Applied, initial.Instantiation.Status);
        var initialJobDefinitionId = db.Target.Stored
            .Single(item => item.Record.Kind == "job_definition"
                && item.Record.ElementKey == "job_lead")
            .Record.RecordId;

        var versionTwoContent = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            [new("job_lead", "Lead Engineer Updated", "Staff", null, null,
                [new(0, "Own delivery")])],
            [position]);
        var versionTwo = await PublishNextVersionAsync(db, template.TemplateId, versionTwoContent);
        var proposal = await db.Adoption.CreateProposalAsync(
            new TemplateUpdateProposalCreate(
                "org_alpha",
                adoption.AdoptionId,
                versionTwo.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        var preview = await db.Adoption.PreviewProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        Assert.Contains(preview.Diff, item => item.Kind == "job" && item.Change == "changed");
        Assert.DoesNotContain(preview.Diff, item => item.Kind == "position");
        var approved = await db.Adoption.ApproveProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                preview.Proposal.RowVersion,
                "user_owner"),
            CancellationToken.None);
        var applied = await db.Adoption.ApplyProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                approved.RowVersion,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Applied, applied.Proposal.Status);

        var jobVersion = Assert.Single(db.Target.JobVersions);
        Assert.Equal(initialJobDefinitionId, jobVersion.JobDefinitionId);
        var updatedJobDefinition = db.Target.Stored
            .Last(item => item.Record.Kind == "job_definition"
                && item.Record.ElementKey == "job_lead")
            .Record;
        Assert.NotNull(updatedJobDefinition.RelatedRecordId);
        Assert.NotEqual(updatedJobDefinition.RecordId, updatedJobDefinition.RelatedRecordId);
        var positionUpdate = Assert.Single(db.Target.PositionUpdates);
        Assert.Equal("pos_lead", positionUpdate.ElementKey);
        Assert.Equal("Team Lead", positionUpdate.TitleOverride);
        Assert.Equal(1, positionUpdate.Headcount);
        Assert.Equal(updatedJobDefinition.RelatedRecordId, positionUpdate.JobVersionId);
        var provisioned = await db.Target.ListProvisionedAsync(
            "org_alpha",
            versionTwo.TemplateVersionId,
            CancellationToken.None);
        Assert.Contains(provisioned, item =>
            item.Kind == "position" && item.ElementKey == "pos_lead");
    }

    [Fact]
    public async Task Adoption_proposals_diff_stale_detection_and_controlled_apply_work()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-proposals");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var versionOneContent = Content(
            [new("ops", null, "Operations", "department", 0, true)],
            responsibilities: [new("finance", "Finance", null, "financial")]);
        var versionTwoContent = Content(
            [
                new("ops", null, "Operations Updated", "department", 0, true),
                new("team", "ops", "Team", "team", 1, false),
            ]);

        using var db = new TemplateDb(path, "org_alpha");
        var (template, versionOne) = await PublishTemplateAsync(db, versionOneContent);
        var adoption = await db.Adoption.AdoptAsync(
            new TemplateAdoptionCreate(
                "org_alpha",
                versionOne.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        var instantiation = await db.Instantiation.ApplyAsync(
            new TemplateInstantiationRequest(
                "org_alpha",
                versionOne.TemplateVersionId,
                adoption.AdoptionId,
                OrganizationTemplateInstantiationModes.Initial,
                new DateOnly(2026, 12, 30),
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateInstantiationStatuses.Applied, instantiation.Instantiation.Status);
        var opsUnit = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.SourceTemplateElementKey == "ops");

        var countsBefore = (
            Units: (await db.Units.ListAsync("org_alpha", true, CancellationToken.None)).Count,
            Roles: (await db.Governance.ListRolesAsync("org_alpha", true, CancellationToken.None)).Count,
            Responsibilities: (await db.Governance.ListResponsibilitiesAsync(
                "org_alpha",
                true,
                CancellationToken.None)).Count);
        var versionTwo = await PublishNextVersionAsync(
            db,
            template.TemplateId,
            versionTwoContent);
        Assert.Equal(
            countsBefore.Units,
            (await db.Units.ListAsync("org_alpha", true, CancellationToken.None)).Count);
        Assert.Equal(
            countsBefore.Responsibilities,
            (await db.Governance.ListResponsibilitiesAsync(
                "org_alpha",
                true,
                CancellationToken.None)).Count);
        var unchangedOps = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.UnitId == opsUnit.UnitId);
        Assert.Equal(opsUnit.Name, unchangedOps.Name);
        Assert.Equal(opsUnit.RowVersion, unchangedOps.RowVersion);

        var proposal = await db.Adoption.CreateProposalAsync(
            new TemplateUpdateProposalCreate(
                "org_alpha",
                adoption.AdoptionId,
                versionTwo.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        var preview = await db.Adoption.PreviewProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        Assert.Contains(
            preview.Diff,
            item => item.Kind == "unit" && item.ElementKey == "ops" && item.Change == "changed");
        Assert.Contains(
            preview.Diff,
            item => item.Kind == "unit" && item.ElementKey == "team" && item.Change == "added");
        Assert.Contains(
            preview.Diff,
            item => item.Kind == "responsibility"
                && item.ElementKey == "finance"
                && item.Change == "removed");

        var approved = await db.Adoption.ApproveProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                preview.Proposal.RowVersion,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Approved, approved.Status);
        var applied = await db.Adoption.ApplyProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                approved.RowVersion,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Applied, applied.Proposal.Status);
        Assert.Equal(
            OrganizationTemplateInstantiationModes.UpdateProposal,
            applied.Instantiation.Instantiation.Mode);
        Assert.Equal(
            OrganizationTemplateInstantiationStatuses.Applied,
            applied.Instantiation.Instantiation.Status);

        var updatedOps = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.UnitId == opsUnit.UnitId);
        Assert.Equal("Operations Updated", updatedOps.Name);
        Assert.True(updatedOps.RowVersion > opsUnit.RowVersion);
        var history = await db.Units.GetHistoryAsync(
            "org_alpha",
            opsUnit.UnitId,
            CancellationToken.None);
        Assert.True(history.Count >= 2);
        var units = await db.Units.ListAsync("org_alpha", true, CancellationToken.None);
        var team = units.Single(item => item.SourceTemplateElementKey == "team");
        Assert.Equal(versionTwo.TemplateVersionId, team.SourceTemplateVersionId);
        Assert.Equal(updatedOps.UnitId, team.ParentUnitId);
        var finance = (await db.Governance.ListResponsibilitiesAsync(
                "org_alpha",
                true,
                CancellationToken.None))
            .Single(item => item.Code == "finance");
        Assert.Equal(GovernanceStatuses.Active, finance.Status);
        var adoptions = await db.Adoption.ListAdoptionsAsync("org_alpha", CancellationToken.None);
        Assert.Contains(adoptions, item => item.AdoptionId == adoption.AdoptionId
            && item.Status == OrganizationTemplateAdoptionStatuses.Superseded);
        Assert.Contains(adoptions, item => item.AdoptionId == newAdoptionId(applied, adoption.AdoptionId)
            && item.Status == OrganizationTemplateAdoptionStatuses.Active
            && item.TemplateVersionId == versionTwo.TemplateVersionId);
    }

    private static string newAdoptionId(
        TemplateUpdateProposalApplyResult result,
        string oldAdoptionId) =>
        result.Instantiation.Instantiation.AdoptionId is { } id && id != oldAdoptionId
            ? id
            : string.Empty;

    [Fact]
    public async Task Stale_proposal_requires_repreview_before_apply()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-stale");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        var versionOneContent = Content(
            [new("ops", null, "Operations", "department", 0, true)]);
        var versionTwoContent = Content(
            [new("ops", null, "Operations Updated", "department", 0, true)]);

        using var db = new TemplateDb(path, "org_alpha");
        var (template, versionOne) = await PublishTemplateAsync(db, versionOneContent);
        var adoption = await db.Adoption.AdoptAsync(
            new TemplateAdoptionCreate(
                "org_alpha",
                versionOne.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        await db.Instantiation.ApplyAsync(
            new TemplateInstantiationRequest(
                "org_alpha",
                versionOne.TemplateVersionId,
                adoption.AdoptionId,
                OrganizationTemplateInstantiationModes.Initial,
                new DateOnly(2026, 12, 30),
                "user_owner"),
            CancellationToken.None);
        var opsUnit = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.SourceTemplateElementKey == "ops");
        var versionTwo = await PublishNextVersionAsync(
            db,
            template.TemplateId,
            versionTwoContent);
        var proposal = await db.Adoption.CreateProposalAsync(
            new TemplateUpdateProposalCreate(
                "org_alpha",
                adoption.AdoptionId,
                versionTwo.TemplateVersionId,
                "user_owner"),
            CancellationToken.None);
        var preview = await db.Adoption.PreviewProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        var approved = await db.Adoption.ApproveProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                preview.Proposal.RowVersion,
                "user_owner"),
            CancellationToken.None);

        await db.Units.UpdateAsync(
            new OrganizationUnitUpdate(
                "org_alpha",
                opsUnit.UnitId,
                opsUnit.UnitType,
                "Manual Rename",
                opsUnit.Code,
                opsUnit.Description,
                opsUnit.EffectiveFrom.AddDays(1),
                "user_owner",
                opsUnit.RowVersion,
                "Manual edit before apply"),
            CancellationToken.None);

        var stale = await Assert.ThrowsAsync<OrganizationConflictException>(
            () => db.Adoption.ApplyProposalAsync(
                new TemplateUpdateProposalDecision(
                    "org_alpha",
                    proposal.ProposalId,
                    approved.RowVersion,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(OrganizationTemplateErrorCodes.ProposalStale, stale.Code);
        var proposals = await db.Adoption.ListProposalsAsync("org_alpha", CancellationToken.None);
        var staleProposal = Assert.Single(proposals);
        Assert.Equal(OrganizationTemplateProposalStatuses.Stale, staleProposal.Status);

        var repreview = await db.Adoption.PreviewProposalAsync(
            "org_alpha",
            proposal.ProposalId,
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Previewed, repreview.Proposal.Status);
        var reapproved = await db.Adoption.ApproveProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                repreview.Proposal.RowVersion,
                "user_owner"),
            CancellationToken.None);
        var applied = await db.Adoption.ApplyProposalAsync(
            new TemplateUpdateProposalDecision(
                "org_alpha",
                proposal.ProposalId,
                reapproved.RowVersion,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(OrganizationTemplateProposalStatuses.Applied, applied.Proposal.Status);
        var finalUnit = (await db.Units.ListAsync("org_alpha", true, CancellationToken.None))
            .Single(item => item.UnitId == opsUnit.UnitId);
        Assert.Equal("Operations Updated", finalUnit.Name);
    }

    [Fact]
    public async Task Purge_all_data_removes_published_template_rows()
    {
        using var database = new SqliteTestDatabase("cronusflow-template-purge");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        using (var db = new TemplateDb(path, "org_alpha"))
        {
            await PublishTemplateAsync(
                db,
                Content([new("ops", null, "Operations", "department", 0, true)]));
        }

        Assert.Equal(1, await OrganizationModuleDatabase.PurgeAllDataAsync(
            path,
            CancellationToken.None));
        foreach (var table in new[]
                 {
                     "organizations", "organization_templates",
                     "organization_template_versions", "template_unit_definitions",
                 })
        {
            Assert.Equal(
                "0",
                Scalar(path, $"SELECT COUNT(*) FROM {table};"));
        }
    }

    private static void Execute(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string? Scalar(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }
}
