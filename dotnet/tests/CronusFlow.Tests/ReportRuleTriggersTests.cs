using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Operations;
using CronusFlow.App.Web.Reporting;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Organizations;
using CronusFlow.Operations;
using CronusFlow.Reporting;

namespace CronusFlow.Tests;

/// <summary>
/// #1147 report-generation rule action and #1152 report schedule occurrence
/// owner-read tests. All data is synthetic.
/// </summary>
public sealed class ReportRuleTriggersTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Report_action_is_exclusive_and_validates_closed_literals_and_inputs()
    {
        var valid = ReportDraft("svc_automation");
        var normalized = RuleDefinitionValidator.Normalize(valid);
        var action = Assert.Single(normalized.Actions!);
        Assert.Equal(RuleCatalogue.ReportGenerateAction, action.Kind);
        Assert.Equal("client-status-report", action.Fields!["reportKey"].GetString());
        Assert.Equal(1, action.Fields!["definitionVersion"].GetInt32());
        Assert.Equal("2026-12", action.Inputs!["month"].GetString());

        var mixed = ReportDraft(
            "svc_automation",
            extraAction: new RuleActionDefinition(
                "event.emit",
                new Dictionary<string, JsonElement>(),
                EmitFields()));
        AssertInvalid(mixed);

        var multi = valid with
        {
            Actions = [valid.Actions![0], valid.Actions![0]],
        };
        AssertInvalid(multi);

        var objectInput = valid with
        {
            Actions =
            [
                ReportAction() with
                {
                    Inputs = new Dictionary<string, JsonElement>
                    {
                        ["month"] = JsonSerializer.SerializeToElement(
                            new Dictionary<string, string> { ["path"] = "event.payload.month" }),
                    },
                },
            ],
        };
        AssertInvalid(objectInput);

        var badFormat = valid with
        {
            Actions = [ReportAction() with
            {
                Fields = ReportFields("format", JsonSerializer.SerializeToElement("html")),
            }],
        };
        AssertInvalid(badFormat);

        var badVersion = valid with
        {
            Actions = [ReportAction() with
            {
                Fields = ReportFields("definitionVersion", JsonSerializer.SerializeToElement(0)),
            }],
        };
        AssertInvalid(badVersion);

        var badLocale = valid with
        {
            Actions = [ReportAction() with
            {
                Fields = ReportFields("locale", JsonSerializer.SerializeToElement("en_US!")),
            }],
        };
        AssertInvalid(badLocale);

        var tooMany = Enumerable.Range(0, 17).ToDictionary(
            index => $"param{index}",
            index => JsonSerializer.SerializeToElement("value"));
        AssertInvalid(valid with
        {
            Actions = [ReportAction() with { Inputs = tooMany }],
        });
    }

    [Fact]
    public async Task Report_rule_stores_human_authority_and_writes_durable_outbox()
    {
        using var world = await World.CreateAsync();
        var store = world.Ops;
        var draft = ReportDraft(world.IdentityId, fixedAt: BaseTime);
        var rule = store.CreateRule(
            world.OrganizationId, draft, "user_owner", BaseTime, "user_owner");
        Assert.Equal("user_owner", rule.ReportingAuthorityUserId);
        Assert.Equal(
            "phase3-v2",
            rule.CatalogueVersion);

        var stored = store.GetRule(world.OrganizationId, rule.RuleId)!;
        Assert.Equal("user_owner", stored.ReportingAuthorityUserId);

        var missing = Assert.Throws<OperationsValidationException>(() =>
            store.CreateRule(
                world.OrganizationId, draft, "user_owner", BaseTime));
        Assert.Equal("report.generation.forbidden", missing.Code);
        var service = Assert.Throws<OperationsValidationException>(() =>
            store.CreateRule(
                world.OrganizationId, draft, "user_owner", BaseTime, "svc_automation"));
        Assert.Equal("report.generation.forbidden", service.Code);

        store.SetRuleStatus(
            world.OrganizationId, rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        var runner = new OperationsRuleRunner(
            store, world.Rbac, world.Trail, world.Diagnostics,
            reportingAuthorityValidator: new AllowValidator());
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(2)));

        var run = Assert.Single(store.ListRuleRuns(world.OrganizationId, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        var action = Assert.Single(run.Actions);
        Assert.Equal("report.generate", action.ActionKind);
        Assert.Equal("report_outbox", action.TargetType);
        Assert.StartsWith("routbox_", action.TargetId, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12", action.ResultJson, StringComparison.Ordinal);

        var outbox = Assert.Single(store.ListReportOutbox(world.OrganizationId));
        Assert.Equal("pending", outbox.Status);
        Assert.Equal(0, outbox.Attempts);
        Assert.Equal(rule.RuleId, outbox.RuleId);
        Assert.Equal(run.RuleRunId, outbox.RuleRunId);
        Assert.Equal("user_owner", outbox.AuthorityUserId);
        Assert.Equal("client-status-report", outbox.ReportKey);
        Assert.Contains("\"month\":\"2026-12\"", outbox.ParametersJson, StringComparison.Ordinal);
        Assert.NotNull(store.ListReportOutboxForRuleRun(world.OrganizationId, run.RuleRunId));

        var claimed = Assert.Single(store.ClaimDueReportOutboxRequests(
            "dispatcher", BaseTime.AddSeconds(30), BaseTime.AddSeconds(2)));
        Assert.Equal("dispatching", claimed.Status);
        Assert.Equal(1, claimed.Attempts);
        var completed = store.CompleteReportOutboxDispatch(
            world.OrganizationId,
            claimed.OutboxId,
            "dispatcher",
            "rg_generation_1",
            BaseTime.AddSeconds(3));
        Assert.NotNull(completed);
        Assert.Equal("dispatched", completed!.Status);
        Assert.Equal("rg_generation_1", completed.GenerationId);
        Assert.Null(completed.ParametersJson);
        Assert.Null(store.CompleteReportOutboxDispatch(
            world.OrganizationId,
            claimed.OutboxId,
            "stale-dispatcher",
            "rg_generation_2",
            BaseTime.AddSeconds(4)));
    }

    [Fact]
    public async Task Report_outbox_retries_pre_handoff_and_terminal_failure_clears_parameters()
    {
        using var world = await World.CreateAsync();
        var rule = world.Ops.CreateRule(
            world.OrganizationId,
            ReportDraft(world.IdentityId, fixedAt: BaseTime),
            "user_owner",
            BaseTime,
            "user_owner");
        world.Ops.SetRuleStatus(
            world.OrganizationId, rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        var runner = new OperationsRuleRunner(
            world.Ops, world.Rbac, world.Trail, world.Diagnostics,
            reportingAuthorityValidator: new AllowValidator());
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(2)));
        var outbox = Assert.Single(world.Ops.ListReportOutbox(world.OrganizationId));

        var claimed = Assert.Single(world.Ops.ClaimDueReportOutboxRequests(
            "dispatcher", BaseTime.AddSeconds(30), BaseTime.AddSeconds(3)));
        var retry = world.Ops.FailReportOutboxDispatch(
            world.OrganizationId,
            claimed.OutboxId,
            "dispatcher",
            "reporting.unavailable",
            retryable: true,
            maxAttempts: 2,
            nextAttemptAt: BaseTime.AddSeconds(10),
            now: BaseTime.AddSeconds(4));
        Assert.NotNull(retry);
        Assert.False(retry!.Final);
        Assert.Equal("pending", retry.Record.Status);
        Assert.NotNull(retry.Record.ParametersJson);

        Assert.Empty(world.Ops.ClaimDueReportOutboxRequests(
            "dispatcher", BaseTime.AddSeconds(40), BaseTime.AddSeconds(9)));
        var second = Assert.Single(world.Ops.ClaimDueReportOutboxRequests(
            "dispatcher", BaseTime.AddSeconds(40), BaseTime.AddSeconds(10)));
        Assert.Equal(2, second.Attempts);
        var terminal = world.Ops.FailReportOutboxDispatch(
            world.OrganizationId,
            second.OutboxId,
            "dispatcher",
            "report.generation.forbidden",
            retryable: false,
            maxAttempts: 2,
            nextAttemptAt: BaseTime.AddSeconds(11),
            now: BaseTime.AddSeconds(11));
        Assert.NotNull(terminal);
        Assert.True(terminal!.Final);
        Assert.Equal("failed", terminal.Record.Status);
        Assert.Null(terminal.Record.ParametersJson);
        Assert.Equal("report.generation.forbidden", terminal.Record.LastErrorCode);
        Assert.Single(world.Ops.ListFailedReportOutboxRequests(world.OrganizationId));
        Assert.Empty(world.Ops.ListBusinessEvents(
            world.OrganizationId, eventType: "outbox.dispatch.failed"));
    }

    [Fact]
    public async Task Missing_or_revoked_report_authority_is_denied_before_generation()
    {
        using var world = await World.CreateAsync();
        var rule = world.Ops.CreateRule(
            world.OrganizationId,
            ReportDraft(world.IdentityId, fixedAt: BaseTime),
            "user_owner",
            BaseTime,
            "user_owner");
        world.Ops.SetRuleStatus(
            world.OrganizationId, rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        var runner = new OperationsRuleRunner(
            world.Ops,
            world.Rbac,
            world.Trail,
            world.Diagnostics,
            reportingAuthorityValidator: new DenyValidator());
        Assert.Equal(1, await runner.ProcessTimeTriggersOnceAsync(BaseTime.AddSeconds(2)));

        var run = Assert.Single(world.Ops.ListRuleRuns(world.OrganizationId, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, run.Status);
        Assert.Equal("action.denied", run.FailureCode);
        var action = Assert.Single(run.Actions);
        Assert.Equal("denied", action.Status);
        Assert.Equal("report.generation.forbidden", action.ResultCode);
        Assert.NotNull(run.ExceptionWorkItemId);
        Assert.Empty(world.Ops.ListReportOutbox(world.OrganizationId));

        var stored = world.Ops.GetRule(world.OrganizationId, rule.RuleId)!;
        var problem = RuleAutomationPolicy.ValidateRuleIdentity(
            world.Ops,
            world.Rbac,
            world.OrganizationId,
            stored,
            out _,
            new DenyValidator());
        Assert.Equal("report.generation.forbidden", problem);
    }

    [Fact]
    public void Host_validator_checks_pinned_publication_scope_parameters_and_human_authority()
    {
        using var temp = new TempDirectory();
        var security = new SecurityStore(Path.Combine(temp.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(temp.Path, "runs.db"));
        var rbac = new RbacService(security, projects);
        var owner = security.CreateUserAccount(
            "Report owner", "report-owner@test.local", "salt", "hash");
        var org = security.CreateOrganization(
            "Report rules org", null, owner.UserId).OrganizationId;
        var project = projects.CreateInOrganization(
            "Client project", null, null, owner.UserId, org);
        var reporting = new ReportingStore(Path.Combine(temp.Path, "reporting.db"));
        var now = BaseTime;
        reporting.CreateTemplateDraft(
            new ReportTemplate(
                ReportingSchemaVersions.Template,
                org,
                "default-project",
                1,
                ReportDefinitionStatuses.Draft,
                "Default project template",
                new ReportPageSettings(),
                new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
                HeaderText: null,
                FooterText: "Confidential report",
                LogoAssetId: null,
                AllowedBlocks: [ReportBlockKinds.Heading, ReportBlockKinds.Paragraph]),
            now);
        reporting.PublishTemplateVersion(org, "default-project", 1, now);
        reporting.CreateDefinitionDraft(
            new ReportDefinition(
                ReportingSchemaVersions.Definition,
                org,
                "client-status-report",
                1,
                ReportDefinitionStatuses.Draft,
                "Client status report",
                new ReportScope(ReportScopeKinds.Project),
                [ReportFormats.Pdf],
                [],
                [],
                [new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Summary")],
                new ReportTemplateReference("default-project", 1)),
            now);
        reporting.PublishDefinitionVersion(org, "client-status-report", 1, now);
        var validator = new ReportingRuleAuthorityValidator(
            reporting, new ReportPublicationService(reporting), rbac);
        var action = ReportAction() with
        {
            Target = new Dictionary<string, JsonElement>
            {
                ["projectId"] = JsonSerializer.SerializeToElement(project.ProjectId),
            },
            Inputs = new Dictionary<string, JsonElement>(),
        };
        var parsed = validator.ValidateRuleAction(org, action, owner.UserId);
        Assert.Equal(project.ProjectId, parsed.ProjectId);
        Assert.Equal("client-status-report", parsed.ReportKey);

        var missingUser = Assert.Throws<OperationsValidationException>(() =>
            validator.ValidateRuleAction(org, action, "user_missing"));
        Assert.Equal("report.generation.forbidden", missingUser.Code);

        var wrongProject = action with
        {
            Target = new Dictionary<string, JsonElement>
            {
                ["projectId"] = JsonSerializer.SerializeToElement("project_other"),
            },
        };
        var projectDenied = Assert.Throws<OperationsValidationException>(() =>
            validator.ValidateRuleAction(org, wrongProject, owner.UserId));
        Assert.Equal("project.denied", projectDenied.Code);

        var badParameters = action with
        {
            Inputs = new Dictionary<string, JsonElement>
            {
                ["unknown"] = JsonSerializer.SerializeToElement("value"),
            },
        };
        var invalid = Assert.Throws<OperationsValidationException>(() =>
            validator.ValidateRuleAction(org, badParameters, owner.UserId));
        Assert.Equal("operations.rule-invalid", invalid.Code);
    }

    [Fact]
    public void Report_schedule_occurrences_require_both_permissions_and_scope_visibility()
    {
        using var temp = new TempDirectory();
        var store = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var rule = store.CreateRule(
            "org_a",
            ReportDraft("svc_automation", fixedAt: BaseTime.AddDays(1)),
            "user_owner",
            BaseTime,
            "user_owner");
        store.SetRuleStatus(
            "org_a", rule.RuleId, true, rule.UpdatedAt, BaseTime);

        var query = new ReportScheduleOccurrenceQuery(
            "org_a",
            BaseTime,
            BaseTime.AddDays(3),
            ProjectId: "project_1",
            AsOf: BaseTime,
            Limit: 50,
            HasReportingRead: true,
            HasOperationsRulesRead: false,
            CanEditInOwner: true,
            IsProjectVisible: _ => true);
        var forbidden = store.ListReportScheduleOccurrences(query);
        Assert.True(forbidden.Forbidden);
        Assert.Empty(forbidden.Occurrences);

        var notVisible = store.ListReportScheduleOccurrences(
            query with { HasOperationsRulesRead = true, IsProjectVisible = _ => false });
        Assert.False(notVisible.Forbidden);
        Assert.Empty(notVisible.Occurrences);

        var allowed = store.ListReportScheduleOccurrences(
            query with { HasOperationsRulesRead = true });
        var occurrence = Assert.Single(allowed.Occurrences);
        Assert.Equal("project", occurrence.ScopeKind);
        Assert.Equal("project_1", occurrence.ProjectId);
        Assert.Equal("client-status-report", occurrence.ReportKey);
        Assert.Equal("default-project", occurrence.TemplateKey);
        Assert.Equal("scheduled", occurrence.Status);
        Assert.Equal("UTC", occurrence.TimeZone);
        Assert.Equal(BaseTime.AddDays(1), occurrence.ScheduledFor);
        Assert.True(occurrence.CanEditInOwner);
        Assert.Equal(
            $"/operations/rules?trigger={Uri.EscapeDataString(occurrence.TriggerId)}",
            occurrence.DeepLink);
        Assert.Equal("1", occurrence.SourceVersion);

        var due = store.ListReportScheduleOccurrences(
            query with
            {
                HasOperationsRulesRead = true,
                AsOf = BaseTime.AddDays(2),
                CanEditInOwner = false,
            });
        Assert.Equal("due", Assert.Single(due.Occurrences).Status);
        Assert.False(due.Occurrences[0].CanEditInOwner);

        var filteredOut = store.ListReportScheduleOccurrences(
            query with { HasOperationsRulesRead = true, ProjectId = "project_2" });
        Assert.Empty(filteredOut.Occurrences);
    }

    [Fact]
    public void Report_schedule_projects_running_current_next_catchup_and_recurrence()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "operations.db");
        var store = new OperationsStore(path);
        var rule = store.CreateRule(
            "org_a",
            ReportDraft("svc_automation", intervalSeconds: 3600),
            "user_owner",
            BaseTime,
            "user_owner");
        store.SetRuleStatus("org_a", rule.RuleId, true, rule.UpdatedAt, BaseTime);
        var trigger = Assert.Single(store.ListTriggers("org_a", rule.RuleId));
        Assert.NotNull(trigger.NextDueAt);

        var runningStart = BaseTime.AddHours(1);
        var nextDue = BaseTime.AddHours(2);
        ExecuteRaw(
            path,
            $"""
            UPDATE triggers
            SET status = 'running',
                claimed_scheduled_for = '{CronusFlow.Operations.RuleTimeSchedules.Canonical(runningStart)}',
                next_due_at = '{CronusFlow.Operations.RuleTimeSchedules.Canonical(nextDue)}'
            WHERE trigger_id = '{trigger.TriggerId}';
            """);
        var running = store.ListReportScheduleOccurrences(new ReportScheduleOccurrenceQuery(
            "org_a",
            BaseTime.AddMinutes(30),
            BaseTime.AddHours(5),
            AsOf: BaseTime.AddHours(2).AddMinutes(30),
            Limit: 50,
            HasReportingRead: true,
            HasOperationsRulesRead: true,
            IsProjectVisible: _ => true));
        Assert.False(running.Forbidden);
        Assert.Equal(
            ["running", "due", "scheduled", "scheduled"],
            running.Occurrences.Select(item => item.Status).ToArray());
        Assert.Equal(runningStart, running.Occurrences[0].ScheduledFor);
        Assert.Equal(nextDue, running.Occurrences[1].ScheduledFor);

        ExecuteRaw(
            path,
            $"""
            UPDATE triggers
            SET status = 'disabled', enabled = 0, next_due_at = NULL,
                claimed_scheduled_for = NULL
            WHERE trigger_id = '{trigger.TriggerId}';
            """);
        var disabled = store.ListReportScheduleOccurrences(new ReportScheduleOccurrenceQuery(
            "org_a",
            BaseTime,
            BaseTime.AddDays(2),
            HasReportingRead: true,
            HasOperationsRulesRead: true,
            IsProjectVisible: _ => true));
        Assert.Empty(disabled.Occurrences);
    }

    [Fact]
    public void Generic_calendar_triggers_exclude_report_action_rules()
    {
        using var temp = new TempDirectory();
        var store = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var reportRule = store.CreateRule(
            "org_a",
            ReportDraft("svc_automation", fixedAt: BaseTime.AddHours(1)),
            "user_owner",
            BaseTime,
            "user_owner");
        store.SetRuleStatus(
            "org_a", reportRule.RuleId, true, reportRule.UpdatedAt, BaseTime);
        var controlRule = store.CreateRule(
            "org_a",
            new RuleDraft(
                "Other time rule",
                null,
                new RuleTriggerDefinition("time", FixedAt: BaseTime.AddHours(1)),
                [],
                [
                    new RuleActionDefinition(
                        "event.emit",
                        new Dictionary<string, JsonElement>(),
                        EmitFields()),
                ],
                "svc_automation"),
            "user_owner",
            BaseTime);
        store.SetRuleStatus(
            "org_a", controlRule.RuleId, true, controlRule.UpdatedAt, BaseTime);

        var calendarRows = store.ListCalendarTriggers(
            "org_a", BaseTime, BaseTime.AddDays(2));
        var only = Assert.Single(calendarRows);
        Assert.Equal(controlRule.RuleId, only.Trigger.RuleId);
        Assert.NotEqual(reportRule.RuleId, only.Trigger.RuleId);
    }

    [Fact]
    public void Report_schedule_weekly_zone_and_url_encoded_deep_link()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "operations.db");
        var store = new OperationsStore(path);
        var draft = ReportDraft(
            "svc_automation",
            fixedAt: null,
            weekly: true);
        var rule = store.CreateRule(
            "org_a", draft, "user_owner", BaseTime, "user_owner");
        store.SetRuleStatus("org_a", rule.RuleId, true, rule.UpdatedAt, BaseTime);
        var trigger = Assert.Single(store.ListTriggers("org_a", rule.RuleId));
        Assert.NotNull(trigger.NextDueAt);
        Assert.Equal(BaseTime.AddHours(4), trigger.NextDueAt!.Value);

        var encodedId = "trg_a/b?c";
        ExecuteRaw(
            path,
            $"""
            UPDATE triggers
            SET trigger_id = '{encodedId}'
            WHERE trigger_id = '{trigger.TriggerId}';
            """);
        var occurrences = store.ListReportScheduleOccurrences(
            new ReportScheduleOccurrenceQuery(
                "org_a",
                BaseTime,
                BaseTime.AddDays(2),
                AsOf: BaseTime,
                HasReportingRead: true,
                HasOperationsRulesRead: true,
                IsProjectVisible: _ => true));
        var first = Assert.Single(occurrences.Occurrences);
        Assert.Equal("America/New_York", first.TimeZone);
        Assert.Equal("scheduled", first.Status);
        Assert.Equal(BaseTime.AddHours(4), first.ScheduledFor);
        Assert.Equal(
            "/operations/rules?trigger=trg_a%2Fb%3Fc",
            first.DeepLink);
    }

    private static RuleDraft ReportDraft(
        string automationIdentityId,
        DateTimeOffset? fixedAt = null,
        int? intervalSeconds = null,
        bool weekly = false,
        RuleActionDefinition? extraAction = null)
    {
        RuleTriggerDefinition trigger = weekly
            ? new RuleTriggerDefinition(
                "time",
                DaysOfWeek: ["mon"],
                LocalTime: "09:00",
                TimeZone: "America/New_York")
            : intervalSeconds is not null
                ? new RuleTriggerDefinition("time", IntervalSeconds: intervalSeconds)
                : new RuleTriggerDefinition(
                    "time", FixedAt: fixedAt ?? BaseTime.AddHours(1));
        var action = ReportAction(includeTimeZone: !weekly);
        return new RuleDraft(
            "Scheduled report",
            null,
            trigger,
            [],
            extraAction is null ? [action] : [action, extraAction],
            automationIdentityId);
    }

    private static RuleActionDefinition ReportAction(bool includeTimeZone = true)
    {
        var fields = ReportFields();
        if (!includeTimeZone)
        {
            fields.Remove("timeZone");
        }

        return new RuleActionDefinition(
            RuleCatalogue.ReportGenerateAction,
            new Dictionary<string, JsonElement>
            {
                ["projectId"] = JsonSerializer.SerializeToElement("project_1"),
            },
            fields,
            new Dictionary<string, JsonElement>
            {
                ["month"] = JsonSerializer.SerializeToElement("2026-12"),
            });
    }

    private static Dictionary<string, JsonElement> ReportFields() => new()
    {
        ["reportKey"] = JsonSerializer.SerializeToElement("client-status-report"),
        ["definitionVersion"] = JsonSerializer.SerializeToElement(1),
        ["templateKey"] = JsonSerializer.SerializeToElement("default-project"),
        ["templateVersion"] = JsonSerializer.SerializeToElement(1),
        ["format"] = JsonSerializer.SerializeToElement("pdf"),
        ["timeZone"] = JsonSerializer.SerializeToElement("UTC"),
        ["locale"] = JsonSerializer.SerializeToElement("en-US"),
    };

    private static Dictionary<string, JsonElement> ReportFields(
        string key,
        JsonElement value)
    {
        var fields = ReportFields();
        fields[key] = value;
        return fields;
    }

    private static Dictionary<string, JsonElement> EmitFields() => new()
    {
        ["type"] = JsonSerializer.SerializeToElement("notification.requested"),
        ["subjectType"] = JsonSerializer.SerializeToElement("operation"),
        ["subjectId"] = JsonSerializer.SerializeToElement("op_1"),
        ["conditionKey"] = JsonSerializer.SerializeToElement("new_work_open"),
        ["attentionType"] = JsonSerializer.SerializeToElement("review"),
        ["severity"] = JsonSerializer.SerializeToElement("normal"),
    };

    private static void AssertInvalid(RuleDraft draft)
    {
        var exception = Assert.Throws<OperationsValidationException>(() =>
            RuleDefinitionValidator.Normalize(draft));
        Assert.Equal("operations.rule-invalid", exception.Code);
    }

    private static void ExecuteRaw(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class AllowValidator : IReportingRuleAuthorityValidator
    {
        public string? ValidateAuthority(
            string organizationId,
            string authorityUserId,
            string? projectId) => null;

        public ReportRuleActionData ValidateRuleAction(
            string organizationId,
            RuleActionDefinition action,
            string? authorityUserId) =>
            ReportRuleActionValues.Parse(action)!;
    }

    private sealed class DenyValidator : IReportingRuleAuthorityValidator
    {
        public string? ValidateAuthority(
            string organizationId,
            string authorityUserId,
            string? projectId) => "report.generation.forbidden";

        public ReportRuleActionData ValidateRuleAction(
            string organizationId,
            RuleActionDefinition action,
            string? authorityUserId) =>
            throw new OperationsValidationException(
                "Denied", "report.generation.forbidden");
    }

    private sealed class World : IDisposable
    {
        private World(
            string path,
            OperationsStore ops,
            RbacService rbac,
            AuditTrail trail,
            WorkflowRunStore diagnostics,
            string organizationId,
            string identityId)
        {
            Path = path;
            Ops = ops;
            Rbac = rbac;
            Trail = trail;
            Diagnostics = diagnostics;
            OrganizationId = organizationId;
            IdentityId = identityId;
        }

        public string Path { get; }
        public OperationsStore Ops { get; }
        public RbacService Rbac { get; }
        public AuditTrail Trail { get; }
        public WorkflowRunStore Diagnostics { get; }
        public string OrganizationId { get; }
        public string IdentityId { get; }

        public static Task<World> CreateAsync()
        {
            var path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-report-rules-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            var security = new SecurityStore(System.IO.Path.Combine(path, "app.db"));
            var projects = new ProjectStore(System.IO.Path.Combine(path, "runs.db"));
            var rbac = new RbacService(security, projects);
            var organization = security.CreateOrganization(
                "Report rules org", null, "user_owner");
            var identity = security.CreateServiceIdentity(
                organization.OrganizationId,
                "automation",
                null,
                [RbacRoles.Manager],
                "user_owner",
                "tok_" + Guid.NewGuid().ToString("N"),
                "sf_test",
                "hash_" + Guid.NewGuid().ToString("N"),
                ["read"],
                null);
            var ops = new OperationsStore(System.IO.Path.Combine(path, "operations.db"));
            ops.SetAutomationIdentityDesignation(
                organization.OrganizationId,
                identity.ServiceIdentityId,
                "user_owner",
                BaseTime);
            var audit = new AuditStore(System.IO.Path.Combine(path, "audit.db"));
            var trail = new AuditTrail(new AuditService(audit), path);
            var diagnostics = new WorkflowRunStore(
                System.IO.Path.Combine(path, "run-diagnostics.db"));
            return Task.FromResult(new World(
                path,
                ops,
                rbac,
                trail,
                diagnostics,
                organization.OrganizationId,
                identity.ServiceIdentityId));
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-report-schedule-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
