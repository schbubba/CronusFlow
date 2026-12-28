# Cross-architecture design review — December 2026

> **Archived:** moved to `docs/reports/archive/` on 2026-12-28. This is a historical record, not current instructions or current figures; see the [docs index](../../README.md) for current reports.


Date: 2026-12-27

Baseline: `origin/main` at `6a7293e` (squash merge of PR #1173).

Scope: independent cross-architecture review of the four proposed records
merged in PR #1173:

1. `docs/design/report-generation-triggers.md` (#1130)
2. `docs/design/dated-source-records.md` (#1131)
3. `docs/design/email-integration.md` (#1133)
4. `docs/design/read-only-databases.md` (#1134)

This review is documentation only. It does not modify the four proposed
records, application code, database schemas, migrations or implementation
issues. No child issue is unblocked. All recommendations below are for
maintainer decision before any record is amended or approved.

## 1. Executive summary

**Verdict: amend before approval. The four directions are sound, but the
package is not ready to authorize implementation as written.**

The records share a coherent first-slice architecture: separate module-owned
SQLite databases, host-mediated workflow and service boundaries, managed-vault
credentials, human-only management and approval rules, local-first operation,
and explicit separation of external provider acceptance from deterministic
repository tests. Reusing Operations time triggers, the Reporting worker,
Calendar owner reads, and existing vault and audit primitives is the correct
direction. A shared queue or scheduler abstraction is not justified: the
existing module-local outboxes have different delivery semantics and already
follow one architectural pattern.

However, eight issues are material enough that an implementation started
from the current text would either fail a security boundary or need rework:

1. **Reporting lifecycle and cleanup are not wired to existing code.**
   `ReportingStore` has no organization purge or reset purge, and
   `OperationsStore.OrganizationTables` omits `rule_runs` and
   `rule_run_actions`. Automatic cleanup names the existing global
   `CleanupExpiredSnapshots` method, which has no organization parameter; the
   organization cleanup route must be defined as organization-scoped or
   restricted to a host operator. The design says these lifecycle paths
   already exist; they do not.
2. **Reporting trigger authority and failure semantics conflict with the rule
   runner and workflow run model.** A service-started workflow can carry a
   delegating `InitiatedByUserId` while also recording
   `ExecutingServiceIdentityId` and `ExecutingAgentId`. Checking only the
   initiator id would allow a run the design says must be refused. Also,
   `OperationsRuleRunner` denies the whole rule run on the first action policy
   failure, and existing cancellation allows only the recorded initiator, not
   any human with `reporting.generate`.
3. **Calendar report schedules would be duplicated and partially leak
   permissions.** `CalendarAutomationTriggerEntryProvider` already projects all
   enabled Operations time triggers with `operations.rules.read`. Adding
   `report_schedule` without filtering creates duplicate entries and exposes
   report-rule names under a weaker permission set.
4. **Dated-record storage and restore assumptions do not match
   `ProjectBackup`.** Project archives use `CREATE TABLE ... AS SELECT`, drop
   constraints, and overwrite deletes a hard-coded table list. Simply adding
   new tables to `ProjectTables` leaves stale rows and weak restored schemas.
5. **Email has a missing loop-prevention boundary, a send-crash duplicate
   window, and an audit-failure duplicate path.** Inbound polling can ingest
   StoryForge's own sent mail, a lease-expired `dispatching` send can be
   retried after SMTP DATA or provider acceptance, and the existing webhook
   pattern of resetting a successful delivery on audit failure is unsafe for
   email. The design has no rule that prevents these outcomes.
6. **Email approval and inbound contracts contradict their schemas.** Approval
   expiry says “needs a new approval,” but `email_draft_approvals` allows one
   decision per draft version. Drafts allow a null `project_id`, while send
   requires an active project grant. `email_trigger_jobs` lacks the mapped
   input snapshot its retry contract requires. The inbound From allowlist is
   routing, not sender authentication.
7. **Database security assumptions are not enforceable as written.** SQLite
   has no database role to enforce `allowedTables`; static SQL validation
   alone cannot bound relation access. The design permits a residual
   DNS-rebinding window and assumes IPv4-mapped addresses are always blocked,
   while `PublicWebhookPolicy.IsPublicAddress` maps them to IPv4. Private
   network access and a single global SQLite root are tenant-manager
   configurable, not operator policy.
8. **Two shared platform seams are missing.** Both #1148 and #1164 need a
   host-step seam in `WorkflowRunService`, but `WorkflowRunService` currently
   hard-codes the approval branch and has no host-step interface.
   `ReportPublicationService`, the catalog endpoints and preview build a static
   `ReportCatalogDefaults.Create()` catalog, and `ReportBinding` has no
   provider version or descriptor hash. Saved-query reporting providers and
   host-generated steps need one shared contract before either child starts.

The decision matrix in §6 classifies each finding. The approval decisions are
collected in §9. Recommended amendments are mapped to exact record sections in
§7. No child issue is ready to implement without at least one amendment or
issue-body scope correction; the readiness table is in §8.

**Review method and limits:** static inspection of the four records and the
implementation evidence in `origin/main`, including repository tests and the
bodies of open issues #1146–#1165. No application code was run, no live email,
calendar, PostgreSQL or SQL Server provider was tested, and no penetration
test was performed. Findings are limited to repository evidence and document
consistency.

## 2. Repository evidence and current architecture

The following facts were verified in this checkout. Design assumptions that
do not match them are called out in the findings.

| Area | Verified implementation | Evidence | Effect on the four designs |
| --- | --- | --- | --- |
| Reporting store | `ReportingStore.cs` owns `reporting.db` with migrations 1–4, WAL, `schema_migrations`, a single-writer gate, immutable published definitions/templates, durable jobs, requests, snapshots, source references and `report_generation_audit_outbox` with `generation_id TEXT NOT NULL`. | `dotnet/src/StoryForge.Reporting/ReportingStore.cs`; `ReportingStore.Snapshots.cs`; `ReportingStoreTests.cs`; `ReportingStoreBackupTests.cs` | #1130 adds migration 5 and trigger provenance. It must update migration-count tests. A rejected trigger audit has no `generation_id` unless the audit contract/outbox changes. |
| Reporting worker and authority | `ReportingGenerationService` has leases, retry bounds, frozen initiator principal, snapshots, artifacts and `HasWorkerAuthority`. It checks `reporting.generate`, `reporting.read`, and `project.read` or `operations.read`. | `dotnet/src/StoryForge.App/Web/Reporting/ReportingGenerationService*.cs`; `ReportingGenerationService.Mapping.cs` | The human-authority model fits the existing frozen-principal check. `HasWorkerAuthority` does not currently require `principal.IsUser`; service identity checks rely on route and token rules, so trigger code must state the stronger check. |
| Reporting cancellation | `CancelGeneration` requires a user principal and `request.InitiatorId == principal.Id`. | `ReportingGenerationService.cs` | The #1130 §7.3 rule allowing any human with `reporting.generate` to cancel trigger jobs is a new policy, not existing behavior. |
| Reporting cleanup and purge | `CleanupExpiredSnapshots(DateTimeOffset now)` clears expired snapshot bytes globally and has no organization parameter. `RunReportingGenerationLoopAsync` calls only `RunWorkerOnce`. There is no `ReportingStore.PurgeOrganization` or `PurgeAllData`. Organization removal and `--reset-owner` purge Operations, Calendar and Webhooks only. | `ReportingStore.Snapshots.cs`; `WebCommand.cs` (`ResetOwnerAsync`, `RunReportingGenerationLoopAsync`, `RunDiagnosticsRetentionLoopAsync`); `RbacEndpoints.Lifecycle.cs` | #1130 §4.5 and §6.4/§8.1 assume lifecycle and cleanup hooks that must be added. A manager-scoped organization route cannot safely call a global cleanup method. |
| Reporting audit validation | `ReportingAuditContract.SafeToken` is `^[A-Za-z0-9][A-Za-z0-9_.:+-]*$` and rejects `@`. `report_generation_audit_outbox.generation_id` is `TEXT NOT NULL`. | `ReportGeneration/Audit/ReportingAuditContract.cs`; `ReportingStore.cs` lines 249–260 | The trigger record uses `source_version` in `id@version` form. It cannot pass the current safe-token validator unchanged, and the proposed rejected-trigger event cannot use the existing outbox without a placeholder/nullable generation id or a separate audit path. |
| Reporting data providers | `ReportDataProviderContracts.cs` defines `IReportDataProvider`, `ReportProviderRequest` (string parameter dictionary), and `IReportDataAuthorizer`. `ReportDataProviderRegistry.Normalize` caps parameters at 20 and 500 characters. `ReportDatasetProjector` removes restricted and ungranted confidential fields. `ReportValueTypes.DateTime` is `date_time`, while parameter types also allow `timestamp` and `enum`. | `dotnet/src/StoryForge.Reporting/ReportDataProviderContracts.cs`; `ReportDataProviderRegistry.cs`; `ReportDatasetProjector.cs`; `ReportConstants.cs`; `ReportDefinitionModels.cs` | #1134/#1165 must map saved-query types and parameters to this contract. `ReportBinding` has only `(Id, Provider, Parameters)` and no provider version or descriptor hash. |
| Reporting catalog | `ReportPublicationService` receives one catalog at construction. `ReportingCatalogEndpoints` and `ReportingGenerationService.Preview` call `ReportCatalogDefaults.Create()` directly. `ReportingProjectCatalog` and `ReportingOperationsCatalog` keep static catalogs. | `ReportPublicationService.cs`; `ReportingCatalogEndpoints.cs`; `ReportingGenerationService.Preview.cs`; `ReportingProjectCatalog.cs`; `ReportingOperationsCatalog.cs` | Saved-query providers cannot be added by only extending `ReportingDataProviders`; validation, publication, catalog routes and preview need one dynamic, scope-aware provider contract. |
| Operations rules and time triggers | `RuleCatalogue.ActionKinds` is closed. `rule_versions` are immutable by trigger. `RuleAutomationPolicy.CanPerformAction` checks every action for the designated automation identity. `OperationsRuleRunner` pre-checks all planned actions and calls `DenyRun` on the first policy failure. Time-trigger statuses are `scheduled`, `due`, `running`, `succeeded`, `failed`, `disabled`, `cancelled`. `ClaimNewSlot` sets `status='due'`, stores `claimed_scheduled_for`, and advances `next_due_at` in the same update. | `dotnet/src/StoryForge.Operations/Rules.cs`; `OperationsStore.Schema.cs` (migration 14 last); `OperationsStore.TimeTriggers.Claiming.cs`; `RuleAutomationPolicy.cs`; `OperationsRuleRunner.cs` | #1130/#1147 need an explicit report-authority branch, action shape changes, and a decision about mixed-action rules. #1131 §4.4’s claim that `next_due_at` is set after completion is wrong for the due/running path. |
| Existing rule and outbox patterns | `operations_outbox` uses request key `rule:<ruleRunId>:<actionIndex>`. `OperationsStore.OrganizationTables` includes triggers, rule_versions, rules and `operations_outbox`, but not `rule_runs` or `rule_run_actions`. `CreateWorkItem` defaults `writeBusinessEvent: true`; `OperationsRuleRunner.FailRun` explicitly uses `writeBusinessEvent: false`. | `OperationsStore.cs`; `OperationsStore.RuleActions.Workflows.cs`; `OperationsRuleRunner.cs` | #1147 must add `operations_report_outbox` to purge lists and define non-recursive failure visibility for event-triggered report rules. |
| Existing calendar overlays | `CalendarEntryTypes.All` has six source types. `CalendarOperationalProviderBase` returns no entries for any non-null `projectId`. `CalendarAutomationTriggerEntryProvider` reads all enabled Operations time triggers with status `scheduled`/`due` using `operations.rules.read`; `OperationsStore.ListCalendarTriggers` does not filter by rule action. Calendar has 93-day range, 2000 entries per source and 500 page limits. | `dotnet/src/StoryForge.App/Web/Calendar/CalendarEntriesModels.cs`; `CalendarOperationalProviders.cs`; `OperationsStore.Calendar.cs`; `CalendarEntriesServiceTests.cs`; `CalendarEntriesApiTests.cs` | #1131/#1152/#1153 must prevent report-action triggers appearing as both `automation_trigger` and `report_schedule`, and must provide project-filter behavior for the new owner reads. |
| Calendar contracts and UI | `openapi.app.json` contains a six-value `PlatformCalendarSourceStatus.source` enum; `CalendarEntriesApiTests` asserts the enum size. UI source labels and filter options are closed lists; existing providers URL-escape deep-link ids. | `openapi.app.json`; `dotnet/tests/StoryForge.Tests/CalendarEntriesApiTests.cs`; `ui/src/pages/calendar/calendarDisplay.ts`; `ui/src/lib/calendarDates.ts` | #1153 must include OpenAPI/generated types, exact test updates, a default-source decision and URL encoding in deep links. |
| Projects, deliverables and backup | `ProjectStore` creates `projects` in `runs.db`. `ProjectEndpoints` uses ETag/`If-Match` but has no `Idempotency-Key` handling; host idempotency applies only to POST `/api/runs` and `/api/projects`. `ProjectBackup.ProjectTables` is a fixed list; overwrite deletes a hard-coded set of tables; export uses `CREATE TABLE ... AS SELECT`, so restored tables from an archive do not carry constraints or indexes. Deliverables are derived in `ui/src/lib/deliverables.ts` and `ProjectDeliverables.tsx` from project runs and artifacts; `runs.length === 0` returns an empty view, and there is no `validated` artifact status. | `ProjectStore.cs`; `ProjectEndpoints.cs`; `SystemEndpoints.cs`; `ProjectBackup.cs`; `ui/src/lib/deliverables.ts`; `ui/src/components/ProjectDeliverables.tsx`; `ArtifactStatus.cs` | #1150/#1151 need explicit subresource idempotency or ETag-only decisions, backup overwrite/schema fixes, and deliverable eligibility/status rules. |
| Workflow runs and steps | `WorkflowRunRecord` stores `InitiatedByUserId`, `ExecutingServiceIdentityId`, `ExecutingAgentId`, `OrganizationId`, `ProjectId` and `RequestKey`. `HostRunStarter.StartForActorAsync` sets `DelegatedByUserId: isService ? actor.UserId : null`; `WorkflowRunService` hard-codes `human.approval@1.0.0` and otherwise calls `_runtime.ExecuteAsync`; there is no generic host-step interface. Python `HANDLERS` and `tests/unit/test_workflow_steps.py` assert an exact platform handler set. | `WorkflowRunRecords.cs`; `IHostRunStarter.cs`; `WorkflowRunService.cs`; `src/inference/workflow/handlers.py`; `tests/unit/test_workflow_steps.py` | #1130/#1148 and #1134/#1164 both need a shared host-step seam and an explicit Python contract-handler decision. Human-only checks must reject service/agent execution fields, not only a null initiator. |
| Email groundwork and gaps | Managed vault entries use hashed scoped runtime names (`connection-calendar-...`, `connection-integration-...`, `connection-webhook-...`), and admin vault routes exist in `src/inference/api/routes.py`. `WebhookInputMapping`, `WebhooksInboundReceiver` and `WebhooksInboundTriggerWorker` provide closed mapping, receipt dedupe, lease/retry and host run start. `CalendarOAuthStateStore` is an in-memory `ConcurrentDictionary`. No SMTP, IMAP, MIME, MailKit, MimeKit or HTML sanitizer dependency exists in the app. `WebhooksOutboundDispatcher` calls `ReleaseSuccessfulDeliveryForAuditFailure` to return a succeeded delivery to `pending` when audit fails. | `src/inference/storage/connections.py`; `src/inference/storage/vault.py`; `src/inference/api/routes.py`; `IHostRunStarter.cs`; `WebhookInputMapping.cs`; `WebhookStore.Inbound.cs`; `WebhooksInboundTriggerWorker.cs`; `CalendarOAuthStateStore.cs`; `StoryForge.App.csproj`; `WebhooksOutboundDispatcher.cs`; `WebhookStore.Delivery.cs` | The host-module boundary, vault and inbound mapping patterns are reusable. The webhook audit-reset behavior is unsafe for non-idempotent email sends. A mail library, MIME stack and provider state binding must be chosen; single-process OAuth state must be qualified for future SaaS. |
| Database groundwork and gaps | Repository modules are Core, Conductor, Reporting, Operations, Calendar, Webhooks and App; there is no `StoryForge.Databases`. All stores use `Microsoft.Data.Sqlite` 8.0.34, WAL, `schema_migrations` and single-writer gates. `PublicWebhookPolicy.IsPublicAddress` maps IPv4-mapped IPv6 to IPv4 before applying IPv4 rules. `FullInstanceBackupService` and `RbacEndpoints.Lifecycle` list modules explicitly. | `dotnet/src/*/*.csproj`; `ReportingStore.cs`; `WebhookStore.cs`; `OperationsStore.cs`; `CalendarStore.cs`; `WebhookTransport.cs`; `FullInstanceBackupService.cs`; `RbacEndpoints.Lifecycle.cs` | #1134 adds a new module/database, which must be added to backup, lifecycle, reset-owner and architecture-boundary tests. Existing address classification cannot be copied unchanged for the stated mapped-address block rule. |

### 2.1 Child issue baseline

All 20 child issues #1146–#1165 were inspected through the GitHub API at the
review baseline. They are open and blocked by their design records. Several
bodies still describe pre-design semantics that conflict with the merged
records (see §8), including:

- #1146 says “automation identity” and extend request/job records, while
  #1130 adds a separate `report_generation_triggers` table and a human
  authority.
- #1147 says capture automation identity and re-check reporting permissions;
  #1130 instead stores a human `reporting_authority_user_id` and never grants
  `reporting.generate` to the automation identity.
- #1148 promises generation id plus local document/artifact references as
  typed outputs and owner/automation checks; #1130 returns a queued job with
  safe ids and refuses service/agent-initiated runs.
- #1149 lists dependencies #1147 and #1148, not #1146; #1130’s dependency
  order includes #1146.
- #1152 uses “paused” and “next occurrence” language and lacks the
  `due`/`running`/catch-up and duplicate-provider rules.
- #1157 and #1158 mention draft/send/read operations or application
  permissions; #1133 prohibits provider draft creation and application
  permissions in the first slice.
- #1159 requires “never retrigger from StoryForge’s own sent mail” and
  mentions triggering Operations events; #1133 does not define loop prevention
  and supports workflow triggers only.
- #1160 asks for verify and schema routes while #1134 §15.1 says #1160 adds
  no engine execution beyond policy hooks.

## 3. Cross-design consistency findings

### X1. Shared host-step seam is missing and specified differently (Amend; high)

**Verified evidence:** `WorkflowRunService.ExecuteCoreAsync` in
`dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunService.cs`
hard-codes `human.approval@1.0.0` and otherwise calls
`_runtime.ExecuteAsync`. `WorkflowRunService` has only an optional
`IWorkflowStepConnectionAuthorizer`, which authorizes a connection capability;
it is not a general host-step executor. `WorkflowStepTypes.Platform`,
`WorkflowCapabilities.Platform`, `src/inference/workflow/handlers.py` and
`tests/unit/test_workflow_steps.py` enforce a closed platform handler set.

**Conflict:** #1130 §5.4 says the host intercepts the step before the runtime
call, and says a Python contract handler “may be added only if the runtime
registry requires one.” #1134 §10 says the Python handler is mandatory and
fail-closed. Both need a seam that does not exist. Two separately designed
interfaces would add two constructor changes and two incompatible lifecycle
implementations.

**Resolution:** Define one narrow Conductor/Core host-step contract (for
example `IHostWorkflowStepHandler` plus a registry keyed by `type@version`),
inject one host implementation in `WebCommand`, and call it in
`ExecuteCoreAsync` before runtime compatibility and Python dispatch. Require
a fail-closed Python handler for every host-only step so the existing exact
handler test stays valid, or explicitly change that test and document the
exception. Specify step start/finish, retry, cancellation, lease-loss and
diagnostic behavior once. Assign implementation to #1148 (or a separately
approved prerequisite), and require #1164 to consume it.

### X2. Saved-query reporting needs one dynamic provider/catalog contract (Amend; high)

**Verified evidence:** `ReportPublicationService` stores one catalog passed at
construction (default `ReportCatalogDefaults.Create()`).
`ReportingCatalogEndpoints` builds `ReportCatalogDefaults.Create()` per
request. `ReportingGenerationService.Preview` also uses
`ReportCatalogDefaults.Create()`. `ReportBinding` in
`ReportDefinitionModels.cs` has only `(Id, Provider, Parameters)`.

**Conflict:** #1134 §11 adds provider id `database.<queryId>` and a
version-qualified descriptor, and #1165’s scope says to extend
`ReportingDataProviders` and catalog endpoints. That does not update
definition validation/publication, catalog routes, preview or version
pinning. A report can bind to a provider that the static catalog does not
know, or later resolve a changed query descriptor without failing closed.

**Resolution:** Define one organization/project/principal-aware provider and
catalog source contract for reporting. Make definition draft/publish,
catalog routes, preview and generation use it. Persist the pinned provider
version and descriptor hash in the report binding or a versioned descriptor
record, and define the exact permission matrix (including existing
`operations.read`/`project.read` worker checks). This is a reporting
architecture prerequisite for #1165, not a database-only extension.

### X3. Lifecycle, purge, reset and backup contracts are incomplete and inconsistent (Amend; high)

**Verified evidence:** `RbacEndpoints.Lifecycle.cs` purges Operations,
Calendar and Webhooks on organization removal. `WebCommand.ResetOwnerAsync`
purges those same three stores. `ReportingStore` has no organization/all-data
purge. `OperationsStore.OrganizationTables` omits `rule_runs` and
`rule_run_actions` and will not include `operations_report_outbox` unless
added. `FullInstanceBackupService` snapshots the fixed list of databases;
`HostBackupService` copies only `runs.db`, `app.db` and `operations.db`.
`ProjectBackup` overwrite uses a hard-coded delete list and restore copies
table definitions from `CREATE TABLE ... AS SELECT`.

**Conflict:** #1130 §4.5 says report rows follow existing `reporting.db`
lifecycle and reset clears both databases; neither is true today. #1131 keeps
milestone/target/approval rows with projects/runs but does not define what
happens to those rows when an organization is removed or a project archive
restores into an old schema. #1133 and #1134 add `email.db` and `databases.db`
with explicit organization purge, but not `--reset-owner`, old-archive
behavior or the existing lifecycle hook signature. #1134 §4.4 leaves restore
network connections “disabled until the vault is available and credentials
resolve,” which could permit automatic re-enable without explicit verify.

**Resolution:** Define one lifecycle contract for the four features: what is
deleted on organization removal, what is deleted on `--reset-owner`, what is
kept intentionally (for example local project records after owner reset), and
which vault entries are removed before rows. Add Reporting purge methods and
lifecycle wiring, include all Operations rule/outbox tables in purge, add
`runs.db` dated rows and `approval_rounds` to project/run ownership or
organization purge as appropriate, and require explicit `disabled`/unverified
state after restore until an operator verifies. Add `email.db` and
`databases.db` to backup, restore organization validation, lifecycle and reset
as applicable.

### X4. Module-local queues and schedulers are the right boundary (Accept)

The records reuse `OperationsTimerLoop`, the Operations rule runner and
outboxes, the Reporting worker, Calendar providers, the host run starter and
module-owned SQLite stores. Operations time triggers, report jobs, webhook
delivery, email sends and inbound triggers have different retry, lease,
approval and unknown-outcome semantics. A shared queue abstraction would
increase coupling and obscure those differences. The correct shared
abstractions are only the host-step seam (X1), dynamic reporting provider
catalog (X2), and lifecycle/backup conventions (X3).

### X5. Local-first defaults are sound; multi-instance/SaaS assumptions need a qualifier (Clarify; no blocker for local-first)

The records correctly keep external services optional and avoid paid
dependencies. However, the host idempotency store, `CalendarOAuthStateStore`,
cleanup cadence state and per-host workers are single-process/in-memory or
local-file based. A future multi-instance deployment needs shared idempotency,
OAuth state, lease coordination, cleanup ownership and per-tenant policy
rooting. The first slice may explicitly support one active host process. Add
that limitation to operator and architecture docs; do not claim horizontal
scale or multi-tenant isolation from host-global settings.

## 4. Security and authorization findings

The table states the threat, impact, existing mitigation, remaining gap in the
proposed design, and proposed resolution. A feature is not treated as secure
merely because it has route authorization and audit events.

| ID / severity | Design | Threat and potential impact | Existing mitigation | Remaining gap | Proposed resolution |
| --- | --- | --- | --- | --- | --- |
| S1 / High | Reporting (#1130) | A tenant manager calls the proposed organization cleanup route. If it calls global `CleanupExpiredSnapshots`, other organizations' snapshots are cleared; a cross-tenant data-lifecycle action occurs with one tenant's permission. | Existing manual CLI cleanup and report role checks; proposed `reporting.manage` check. | The proposed route is organization-scoped but the existing method has no organization parameter; no persisted cleanup cadence or org-scoped method is defined. | Choose either a host-operator-only global maintenance route (no tenant manager access) or add organization-scoped cleanup in `ReportingStore` and use it in the route. Define cadence state and per-organization audit. |
| S2 / High | Reporting (#1130) | A service-token-started workflow has a delegating human `InitiatedByUserId` and `ExecutingServiceIdentityId`/`ExecutingAgentId`. Checking only the initiator id would let an automation path execute human-only report generation. | Existing `WorkflowRunRecord` stores all three fields; `HasWorkerAuthority` checks frozen permissions. | #1130 §5.4 checks only a human initiator and does not state that executing service/agent fields must be null; `HasWorkerAuthority` does not itself assert `IsUser`. | Require an active human initiator with `ExecutingServiceIdentityId == null` and `ExecutingAgentId == null`, plus a direct human check at trigger acceptance and worker render. Add service-token and agent-token tests. |
| S3 / High | Reporting (#1130) | Stale or revoked human authority is reused indefinitely by a rule, or an operator cannot tell why a scheduled report stopped. | Frozen initiator and `HasWorkerAuthority` recheck before render; visible failure state. | No handover flow, no explicit blocked-rule UI contract, and authority failure codes differ between precheck (`action.denied`) and proposed dispatch (`report.generation.forbidden`). | Keep human-only authority for the first slice but add blocked-rule visibility, authority user display, one safe refusal code/status contract, and a documented new-version handover flow. |
| S4 / High | Reporting (#1130) | A rule mixes `report.generate` with other actions. The reporting authority loses permission; `OperationsRuleRunner` denies the whole run, so unrelated business actions stop silently or duplicate-retry expectations are unclear. | `OperationsRuleRunner` pre-checks every action and calls `DenyRun`; action batch is atomic. | Design does not define mixed-action behavior, whether report denial isolates from other actions, or how an outbox failure relates to the already-succeeded rule run. | For the first slice either reject mixing `report.generate` with other actions at rule validation or explicitly document whole-run denial. Define trigger status, retry, exception and audit behavior for precheck denial versus outbox refusal. |
| S5 / High | Reporting (#1130) | A job is accepted by Reporting but the response is lost; outbox retries exhaust and the terminal failed row is followed by a new rule run with a new key, creating a second report job. | Reporting unique idempotency key plus fingerprint and Operations outbox retry key. | No reconciliation against Reporting by trigger/request key before marking an outbox row terminal failed. | On final attempt before terminal `failed`, reconcile the outbox request key against Reporting. If a generation exists, mark dispatched with its id; only terminalize when Reporting confirms no job. Add a response-loss test that reaches the attempt limit. |
| S6 / Medium | Reporting (#1130) | A terminal report outbox failure creates an exception work item; `CreateWorkItem` defaults `writeBusinessEvent: true`, so an event-triggered report rule can react to its own failure event and recurse. | `OperationsRuleRunner.FailRun` sets `writeBusinessEvent: false`; existing event rules filter events. | #1130 §4.3/§7.1 does not require suppression for report failure work items. | Create report failure work items with `writeBusinessEvent: false` or filter report-generated exception events. Add a recursive event-trigger test. |
| S7 / Medium | Reporting (#1130) | Audit metadata fails validation after a job is accepted, or a rejected trigger cannot be audited durably. `source_version` uses `id@version` while `SafeToken` rejects `@`; `report_generation_audit_outbox.generation_id` is `NOT NULL`; cleanup count/cutoff metadata is not in the existing event contract. | Closed reporting audit contract, safe-token validator, mandatory preflight and audit outbox retries. | New events and value formats are not yet compatible with the existing validator/outbox; no durable path for a rejected trigger with no generation id. | Choose safe token format(s) (`id:version` or explicit value allowlist), add exact event metadata definitions, and add a nullable/dedicated rejected-trigger audit field or separate durable audit table/path. Define audit-unavailable behavior for trigger rejection. |
| S8 / High | Dated/Calendar (#1131) | A trigger for a report rule appears in both `automation_trigger` and `report_schedule`. A caller with only `operations.rules.read` can see report-rule names through the old overlay without `reporting.read`, and users see duplicate entries with conflicting actions. | Calendar providers run permission checks and return partial source status; existing automation provider requires `operations.rules.read`. | `ListCalendarTriggers` does not filter by rule action and the new design does not exclude report rules or reconcile permissions. | Exclude rules whose active version contains `report.generate` from `CalendarAutomationTriggerEntryProvider`, or make one provider authoritative. Require both permissions on the report schedule read and publish one action model. Add cross-permission and duplicate tests. |
| S9 / Critical | Email (#1133) | Inbound polling sees a message StoryForge itself sent (sent folder, Gmail list/history, forwarding or a self-addressed workflow). A workflow triggers itself repeatedly; duplicate mail or runaway runs. | Sender allowlist and receipt dedupe; provider account controls. | No host-added sent marker or sent-message identity suppression. #1159 explicitly requires “never retrigger from StoryForge's own sent mail,” but #1133 does not define it. | Add a host-only sent marker and record provider message ids/RFC Message-ID for outbound sends; ignore matching messages before mapping. Define forwarding/alias limits and add loop tests. |
| S10 / High | Email (#1133) | Worker crashes or loses its lease after SMTP DATA or provider send acceptance but before updating success. A lease-expired `dispatching` row is retried and delivers a duplicate email. | Send lease and deterministic idempotency key; `unknown` state for ambiguous responses. | No persisted handoff phase/checkpoint; crash recovery for a `dispatching` row is undefined. `attempts` alone cannot prove whether handoff started. | Persist handoff start/phase (`handoff_started_at` or equivalent). Only `pending` rows auto-retry. A lease-expired row after possible handoff becomes `unknown` and opens one exception; never auto-retry it. Add crash-point tests. |
| S11 / High | Email (#1133) | Message was accepted by provider, then background audit fails. Reusing the webhook rollback pattern resets success to pending and sends again. | Mandatory audit preflight for mutations; webhook has explicit rollback for idempotent HTTP delivery. | #1133 §6.5 says background audit failure “fails the send or trigger visibly” without distinguishing pre- and post-handoff behavior. | Keep accepted sends accepted even if post-handoff audit fails; record an audit-gap diagnostic or non-retryable exception. Pre-handoff audit failure may keep pending/failed. Reject reuse of webhook success rollback for email. |
| S12 / High | Email (#1133) | Inbound From allowlist is treated as sender authentication. A forged From address/domain passes; a workflow starts under the binding's service identity. | Connection TLS/authentication; sender allowlist; provider authentication; least-privilege design intent. | The design explicitly does not verify SPF/DKIM/DMARC and provides no provider authentication-results check or quarantine/approval step. | Treat the allowlist as routing, not authentication. Require provider-verified authentication evidence where available, use a trusted relay or quarantine/approval for high-privilege workflows, or record explicit operator acceptance with least-privilege bindings. Add spoofed-sender tests. |
| S13 / High | Email (#1133) | Two attachments/bindings share one mailbox: one cursor or receipt dedupe consumes a message before the other sees it. IMAP message identity ignores folder/`UIDVALIDITY`. | One cursor per connection+mailbox; receipt dedupe by connection+provider message id. | Bindings are only unique by organization+name; multiple bindings can share a connection/mailbox; dedupe/cursor scope conflicts with that. | First slice: enforce one active binding per connection/mailbox (unique constraint) and one cursor, or move to per-binding ingestion with a shared stage. Define IMAP canonical identity including folder and `UIDVALIDITY`; add multi-binding and replay tests. |
| S14 / High | Email (#1133) | Mapped inbound `subject`/`text`/`htmlText` become workflow inputs and are persisted, while the record says raw content exists only in memory and defines no schema field for the mapped snapshot. | Bounded 16 KiB mapping, run retention, raw MIME discarded. | `email_trigger_jobs` has no `mapped_inputs_json`; `email_trigger_jobs` retry cannot start a run after raw content is discarded; retention claim is inaccurate. | Add bounded `mapped_inputs_json` written in the receipt/trigger transaction and purged with the trigger. State that mapped fields follow trigger/run retention, and bound or exclude body mapping if that is unacceptable. |
| S15 / High | Databases (#1134) | SQLite relation allowlist relies on static SQL parsing and a “database role” that SQLite does not have. A view, CTE, subquery or missed reference can read non-allowlisted tables in the same file. | `Mode=ReadOnly`, `query_only=ON`, path boundary, parser review. | Read-only mode blocks writes, not relation reads; no SQLite authorizer callback or base-relation validation for views; parser dependency is unnamed. | Add a SQLite authorizer callback or equally strong hard relation allowlist (allow read operations on declared relations/functions; deny `ATTACH`, `PRAGMA`, `load_extension`, temp objects and unresolved relations). Validate view base relations or disallow views. Add parser/dialect choice and fail-closed tests. |
| S16 / High | Databases (#1134) | Network database credential is sent to a host after DNS rebinding, or an IPv4-mapped/6to4/Teredo address bypasses the stated block policy. | Allowlist, TLS mandatory, resolver re-check, pinned socket where driver supports it, existing public-address classifier. | §8.2 permits a residual DNS-rebinding window when the driver cannot separate server name/address; `PublicWebhookPolicy.IsPublicAddress` maps IPv4-mapped IPv6 to IPv4 and accepts public mapped forms, contrary to the stated always-block rule. | Reject the residual-window allowance: require IP-literal host with matching certificate or a driver-level pinned-address capability; fail closed otherwise. Implement a database-specific address classifier and tests for mapped/6to4/Teredo and DNS answer changes. |
| S17 / High | Databases (#1134) | Organization manager changes `allowPrivateNetwork`, `allowedAddresses` or SQLite relative path, reaching internal network services or another tenant's SQLite file under one global root. | `databases.manage` human-only route, TLS/allowlist schema, file path policy. | Private-network opt-in and one global `Database:SqliteRoot` are tenant-configurable, not operator-approved; files are not organization-exclusive by default. | Split host-operator policy from organization connection choices: operator defines allowed roots/targets/private ranges; organization chooses only approved targets. If that is out of scope, explicitly limit to single-operator local install and document the SaaS prerequisite. |
| S18 / High | Databases (#1134) | Workflow query results containing `confidential` data are stored in run outputs readable by project viewers; sensitivity labels are self-declared by a manager. | `ReportDatasetProjector` filters restricted/granted confidential fields for reports; runner caps output. | Workflow path has no sensitivity grant/filter and run output authorization does not require `databases.execute`; design says restricted excluded but confidential allowed in workflows. | Define workflow output policy: easiest safe first slice is public/internal columns only for workflow use; otherwise require explicit confidential grant/redaction and document that run readers inherit row access. State sensitivity is manager-declared metadata, not independent classification. |
| S19 / High | Databases (#1134) | `databases.execute` is granted to default manager/contributor roles, and Operations automation identities use those roles. A workflow can execute saved queries without a separate database grant. | Existing `RuleAutomationPolicy.AllowedRoles` includes Contributor/Manager; design says service identities need a role granting permission. | No explicit opt-in boundary for service-identity database execution; default role grant passes the check. | Make service-identity execution an explicit separate grant, or require an active human run owner with `databases.execute` unless a dedicated approved database service binding exists. Test designated Operations automation identity denial without opt-in. |
| S20 / Medium | Email (#1133) | Queued send continues after approver loses `email.send` or leaves organization, or multi-user self-approval weakens separation. | Approval records actor; dispatch rechecks connection/grant/project/workflow/service identity. | No approver active/permission recheck at dispatch; self-approval is stated only for single-user local install and not decided for multi-user; approval expiry conflicts with unique decision per version. | Decide self-approval policy per deployment size. Recheck approver active and `email.send` at dispatch or explicitly define approval immutability. Resolve expiry by requiring a new draft version (or a redesigned attempt-scoped approval). |
| S21 / Medium | Cross-cutting | Old backups/archives or reset-owner leave credentials or stale rows in one module while deleting another module; restore auto-enables network database connections or email connections after vault resolution. | Full-instance backup includes vault files; lifecycle purges some modules; explicit restore validation. | Reporting/email/databases/project dated rows are not in one consistent purge/reset contract; restore state wording allows implicit re-enable. | Apply X3: uniform per-store purge/reset/backup rules, explicit disabled/unverified state until operator verify, and tests for old archives, vault failure ordering and cross-store deletion. |

### 4.1 Threat-model gaps not solved by authorization checks

- **Reporting parameters and output bytes:** The design correctly clears outbox
  parameters on terminal transition and keeps them out of audit. It must also
  keep `report.cleanup.completed` metadata bounded and ensure a rejected
  trigger audit path does not require a generation id or echo parameters.
- **Report downloads:** Existing `GetDownload` requires project visibility and
  `reporting.read` plus `artifact.read`; organization downloads require
  `reporting.read`. Trigger-generated outputs use those routes. The design
  should state that all local output links use these checks and never a
  signed URL or bearer link.
- **Calendar overlays:** Existing calendar queries are read-only and use
  permission-checked providers. The new risk is cross-source duplication and
  permission mismatch (S8), not calendar writes. Deep links must URL-escape
  ids and owner reads must recheck project visibility before returning titles.
- **Audit:** Safe metadata allowlists are strong, but reporting’s new event
  values and email’s new category must be added to the exact contract/tests.
  A background audit failure must never cause a non-idempotent side effect to
  repeat (S11).

## 5. Individual design assessments and long-term fit

### 5.1 Reporting generation triggers (#1130)

**Sound decisions:** reusing Operations time/event triggers and the existing
Reporting worker; one durable outbox and reporting trigger key; pinned
report/template versions; literal parameters only; human-only authority;
terminal outbox parameter clearing; local delivery only; no second scheduler
or renderer. The existing Reporting idempotency and frozen-principal worker
model supports these decisions.

**Why it is not ready:** the record assumes Reporting lifecycle/reset/purge
and organization-scoped cleanup that do not exist (R/X3, R5). Its workflow
human check can be satisfied by a service-token-delegated run (R2). Its
cancellation rule conflicts with `CancelGeneration` (R4). Rule denial,
mixed-action behavior, terminal outbox reconciliation and failure-event
recursion are unresolved (R3, R7, R8). The audit contract cannot accept the
stated `source_version`/rejected-trigger formats (R6). The action validator
currently allows `inputs` only for `workflow.run.request` and caps them at 16,
not 24 (R9). `ReportTriggerService` ownership is ambiguous: the design says
both “Reporting owns” and “the host implements” it (R11). The existing
automation-trigger calendar provider will duplicate report schedules unless
coordinated with #1131 (D1).

**Assessment: Amend before approval.** Keep the human-authority model, but
make `report.generate` exclusive or define mixed-action denial, add explicit
human-actor and workflow-run checks, add lifecycle/purge and org-scoped cleanup
contracts, align audit tokens/events, and add terminal outbox reconciliation.

### 5.2 Dated source records (#1131)

**Sound decisions:** owners remain authoritative; milestones and deliverable
targets are date-only with an explicit IANA zone; deliverable targets attach
to declared workflow outputs rather than artifacts; approval deadlines are
relative and materialized per round with no auto-expiry; calendar stays
read-only with no new `calendar.db` tables or recurrence engine; no reminders
or external sync in this slice.

**Why it is not ready:** `next_due_at` is already advanced to the next slot
when a trigger enters `due`, while `claimed_scheduled_for` holds the current
slot; the design’s projection model is wrong and lacks catch-up/`running`
handling (D1). The existing automation-trigger provider projects all enabled
Operations time triggers, so a report rule would appear twice and leak under
the weaker permission (D1/S8). Owner read interfaces for milestones, targets
and approval deadlines are unnamed; existing Operational providers return
empty for a project filter, and `ListPendingApprovals` is project-only (D2).
Project subroutes have no `Idempotency-Key` support (D3). `ProjectBackup`
overwrites only a hard-coded table list and restores `CREATE TABLE AS SELECT`
schemas without constraints (D4). Deliverable targets before the first run
conflict with the runs-derived deliverable UI, and “latest validated artifact”
uses a status that does not exist (D5). `approval_rounds` does not define how
synthetic `changes_requested` system rows map to open intervals (D6).
`dueTimeZone` is described as affecting overdue day semantics while overdue is
an instant comparison (D7). OpenAPI/generated schema updates, default source
selection, URL encoding and UI permission behavior are missing from #1153
(D8).

**Assessment: Amend before approval.** The record types themselves are
sufficient. Fix the occurrence model, duplicate-provider ownership, owner read
contracts, backup/restore, deliverable rule and approval-round semantics.

### 5.3 Email integration foundation (#1133)

**Sound decisions:** host-owned `StoryForge.Email`/`email.db`; credentials in
the managed vault; mailbox as system of record; local SMTP/IMAP first with
Gmail/Graph optional and off by default; immutable draft versions and
mandatory human approval bound to content hash; durable send outbox;
`unknown` outcomes never replayed; explicit project grants; no workflow-package
credentials; poll-only inbound with closed mapping; external/paid acceptance
separated from deterministic tests.

**Why it is not ready:** no loop prevention for StoryForge-originated mail
(E1) despite #1159 requiring it; no persisted handoff phase for crash recovery
after provider acceptance (E2); background audit failure can duplicate a send
if the webhook rollback pattern is reused (E3); approval expiry contradicts
unique decision per draft version (E4); nullable project id conflicts with
project grant checks and RBAC roles are not an exact matrix (E5/E6); inbound
From allowlist is not authentication (E7); multiple bindings on one mailbox
share cursor/dedupe identity (E8); trigger schema lacks mapped-input storage
and the memory-only retention claim is false (E9); inbound fetch/attachment
limits are not provider-specific (E10); HTML is “sanitized or rejected” with
no sanitizer dependency (E11); durable idempotency is optional, cleanup/expiry
execution and old-archive/reset behavior are missing (E12/X3); OAuth state
reuse and path errors need correction (E13); mail library/licence choice is an
unresolved prerequisite (E14). The 7-day failed-retry window is coherent with
the 7-day content purge and does not need to change (E15), but its rationale
should be stated.

**Assessment: Amend before approval.** The architecture boundary is right.
The send/inbound state machines and inbound trust boundary must be fixed
before #1155/#1159 start.

### 5.4 Read-only databases (#1134)

**Sound decisions:** host-owned `StoryForge.Databases`/`databases.db`;
SQLite-first using existing `Microsoft.Data.Sqlite`; PostgreSQL/SQL Server
optional behind adapters; vault-only secrets; saved parameterized queries only;
single read-only statements; typed parameters; bounded results/timeouts;
safe audit/error redaction; explicit workflow/reporting use; no result table,
queue or arbitrary SQL from packages.

**Why it is not ready:** SQLite allowlist enforcement assumes a database role
that does not exist (DB1); parser/dialect/function policy and dependency are
unnamed (DB2); network DNS pinning permits a residual rebinding window and the
mapped-address rule conflicts with the reusable classifier (DB3); private
network/SQLite root authority is tenant-configurable (DB4); version records do
not pin connection/project and lack an ETag/concurrency field (DB5); workflow
host-step principal precedence and lifecycle are unspecified (DB6/X1);
confidential query results in workflow outputs lack a grant/visibility model
(DB7); reporting integration relies on a static catalog and omits existing
reporting `operations.read`/`project.read` checks and type mapping (DB8/X2);
#1160 asks for verify/schema routes while disclaiming all engine execution
(DB9); reset-owner, old archive and restore disabled-state rules are missing
(DB10/X3); several type/placeholder/DDL details need exact contracts (DB11).

**Assessment: Amend before approval; reject the SQLite-role and residual-DNS
assumptions.** Do not start #1160/#1161 until the enforcement and parser
contract is explicit.

### 5.5 Long-term platform fit

The package points in the right direction for a general-purpose declarative
workflow and business-operations platform:

- **Consistent host mediation:** workflows name capabilities (report, saved
  query, future email step) and never hold SQL, mail credentials or provider
  clients. The missing shared host-step seam (X1) must be built once so future
  host capabilities do not add one-off branches to `WorkflowRunService`.
- **Owner boundaries:** Operations owns schedules, Reporting owns generation,
  Projects/Conductor own project dates, Calendar reads owner models, and new
  Email and Databases modules own their stores. This is the right module
  boundary; no cross-module SQLite reads are proposed.
- **Extensibility:** vault, adapter/provider contracts and typed owner
  records are reusable. Dynamic reporting providers (X2) are the one missing
  extension point; without it, every data source will need report-engine code
  changes.
- **Local-first and future SaaS:** local-first defaults, disabled optional
  providers and explicit external acceptance are good. Host-global SQLite
  roots, tenant-configurable private network access, in-memory OAuth state and
  single-process idempotency/cleanup must be documented as local/single-host
  constraints. A SaaS deployment will need operator-owned tenant targets and
  shared state; the current design should not imply those already work.
- **Migration cost:** the records are additive with new databases. The main
  long-term costs are the host-step seam, report provider catalog, lifecycle
  purge contract and database enforcement contract. Fixing these now is
  cheaper than changing multiple modules after implementation.
- **Do not add a generic queue or scheduler layer now.** Keep module-local
  outboxes/workers and share only the narrow interfaces above.

## 6. Consolidated decision matrix

Classification key: **Accept** = sound; **Clarify** = sound but needs precise
text; **Amend** = specific change needed; **Reject** = do not proceed with this
sub-decision; **Defer** = later feature or external evidence. “Approval” means
the decision needs maintainer approval; “No” means an implementation detail or
clarification after the approved contract.

| Design | Decision/question | Current proposal | Finding | Recommended resolution | Approval required? | Implementation impact |
| --- | --- | --- | --- | --- | --- | --- |
| Cross-cutting | Shared host-step seam (X1) | #1130 §3.2/§5.4: host intercepts `report.generate`; Python handler “may be added”; #1134 §10: host seam, mandatory Python fail-closed handler. | **Amend.** `WorkflowRunService` hard-codes approval and has no host-step interface; Python `HANDLERS` and tests require exact handler set; two designs would add two seams. | Define one narrow `IHostWorkflowStepHandler`/registry in Conductor/Core, inject once in `WebCommand`, require a fail-closed Python handler for every host-only step, and assign seam implementation to #1148 (or an approved prerequisite) with #1164 consuming it. | Yes | Touches `WorkflowRunService` constructor/execution, `WorkflowStepTypes.Platform`, `WorkflowCapabilities.Platform`, `src/inference/workflow/handlers.py`, `tests/unit/test_workflow_steps.py`, host wiring, step tests. |
| Cross-cutting | Dynamic reporting provider catalog (X2) | #1134 §11 adds `database.<queryId>` providers and catalog exposure; #1165 says extend `ReportingDataProviders` and catalog endpoints. | **Amend.** `ReportPublicationService`, catalog routes and preview use static `ReportCatalogDefaults.Create()`; `ReportBinding` has no version/descriptor hash; publish/preview validation cannot see saved queries. | Add one organization/project/principal-aware catalog/provider source contract; make draft/publish, catalog routes, preview and generation use it; persist pinned provider version and descriptor hash. | Yes | Changes `ReportPublicationService`, `ReportDefinitionModels`, `ReportingCatalogEndpoints`, `ReportingGenerationService.Preview`, provider registry/wiring, migration/tests. |
| Cross-cutting | Lifecycle, purge, reset and backup (X3) | #1130 §4.5 claims existing purge/reset; #1131 §8 keeps dated rows with projects/runs; #1133 §4.4 and #1134 §4.3/§4.4 add org purge only. | **Amend.** No Reporting purge; Operations purge omits rule runs/actions; lifecycle/reset purge only Ops/Calendar/Webhooks; old-archive and restore-state behavior incomplete. | Define one per-store contract for organization removal, `--reset-owner`, backup/restore, vault ordering and old-archive behavior; add missing purge methods/lists and tests; restore network connections disabled until explicit verify. | Yes | Touches `RbacEndpoints.Lifecycle.cs`, `WebCommand.ResetOwnerAsync`, store purge methods, `FullInstanceBackupService`, module backup tests. |
| Cross-cutting | Module-local queues/schedulers (X4) | Separate Operations outbox, Reporting worker, webhook/email/database workers; no shared queue. | **Accept.** Delivery/retry/approval semantics differ by module; existing module-local outbox pattern is coherent. | Keep module-local queues and workers; share only host-step, provider catalog and lifecycle contracts. | No | No new generic queue/scheduler infrastructure. |
| Cross-cutting | Future multi-instance/SaaS (X5) | Local-first defaults; in-memory host idempotency/OAuth state and per-host loops; global SQLite root/private network controls. | **Clarify/Defer.** Local-first works, but multi-instance/SaaS needs shared state, operator policy and tenant isolation; not stated as a limit. | Document single-host first-slice limitation; require shared state/policy work in a future design; do not claim SaaS readiness. | No (Clarify); yes if SaaS scope is added | Operator/architecture docs; future shared state and policy issue. |
| Reporting | Single human authority model (R1/X3) | #1130 §5.3/§6.1: rule version stores `reporting_authority_user_id`; human-only checks; new version on authority loss. | **Accept/Clarify.** Fits existing frozen-principal check, but no handover/visibility flow and failure semantics differ between runners. | Keep for first slice; add blocked-rule/authority UI, one safe refusal code and a documented new-version handover flow; never fall back to service identity. | No (model); yes for handover UX/scope if desired | Reporting trigger/rule detail fields, UI state, authorization tests. |
| Reporting | Workflow human-only check (R2/S2) | #1130 §4.1/§5.4: run must have active human `InitiatedByUserId`; service/agent runs refused. | **Amend.** Service-token runs can have delegating `InitiatedByUserId` plus `ExecutingServiceIdentityId`/`ExecutingAgentId`; `HasWorkerAuthority` does not itself assert `IsUser`. | Require active human initiator and null executing service/agent fields at step acceptance and dispatch; add direct human check in worker authority; tests for human, service, agent and Operations-started runs. | Yes | `WorkflowRunRecord` access check, host step handler, worker authority, tests. |
| Reporting | Mixed-action rule and authority denial (R3/S4) | #1130 §5.3/§7.1: rule actions checked through `RuleAutomationPolicy`; report refusal code; failure visible. | **Amend.** `OperationsRuleRunner` denies the entire run on first policy failure; design does not say whether `report.generate` may mix with other actions or how status/retry/exception behaves. | For first slice reject mixing `report.generate` with other actions at rule validation, or explicitly document whole-run denial. Define one refusal code/status/retry contract for precheck versus outbox failure. | Yes | Rule validator, `RuleAutomationPolicy`, `OperationsRuleRunner`, rule DTO/UI, tests. |
| Reporting | Cancellation policy (R4) | #1130 §7.3: any active human with `reporting.generate` may cancel trigger job; existing manual initiator behavior unchanged. | **Amend.** `CancelGeneration` currently permits only a user principal who is the recorded initiator; trigger-aware cancellation is new. | Choose explicitly: authority-only cancellation (document) or new trigger-aware rule allowing active human with `reporting.generate` on scope; define behavior after authority loss; tests. | Yes | `ReportingGenerationService.CancelGeneration`, endpoint authorization, audit/tests. |
| Reporting | Cleanup scope, cadence and API (R5/S1) | #1130 §6.4/§8.1: automatic `CleanupExpiredSnapshots(now)` once per 24 h; org route `POST .../reporting/cleanup` with `reporting.manage`. | **Amend.** Existing store method is global with no org parameter; loop does not call cleanup; no persisted cadence; CLI audit path unclear. Organization manager could clear other tenants. | Choose host-operator-only global maintenance or add org-scoped cleanup; call it from the existing reporting loop/startup with bounded per-org work; specify persisted cadence or once-per-process behavior and audit path. | Yes | `ReportingStore.Snapshots.cs`, `WebCommand` loop, Reporting endpoint/CLI, audit/tests. |
| Reporting | Audit contract compatibility (R6/S7) | #1130 §4.2/§6.2: `source_version` in `id@version` form; `report.trigger.rejected`; `report.cleanup.completed` metadata. | **Amend.** `SafeToken` rejects `@`; audit outbox requires non-null `generation_id`; new event metadata/count not defined; rejected trigger has no generation id. | Choose safe token format(s), add exact event metadata definitions, add nullable/dedicated rejected-trigger audit field or separate durable path, define audit-unavailable behavior. | Yes | `ReportingAuditContract`, `ReportingAuditEvents`, schema migration, audit outbox tests. |
| Reporting | Terminal outbox failure reconciliation (R7/S5) | #1130 §4.3/§7.2: transient retry; terminal `failed` clears parameters; new rule run creates new key. | **Amend.** If Reporting accepted the job but responses are lost until attempts exhaust, a new rule run creates a second job. | Before terminal `failed`, reconcile by request/trigger key; if job exists mark dispatched; only fail when Reporting confirms no job. Add response-loss-at-limit test. | Yes | Operations outbox dispatcher host boundary, reporting lookup contract, tests. |
| Reporting | Action validation, inputs and UI shape (R9) | #1130 §5.3: closed action shape; parameter map; #1147 adds validator/DTO/UI. | **Clarify/Amend.** Existing validator rejects `inputs` except `workflow.run.request` and effective input limit is 16, not 24; store read/write and authority insert paths not named. | Keep or explicitly change the 16-input limit; name exact validator change, scalar conversion, authority column insert/read paths, action DTO and Operations UI fields. | No (use exact contract; yes if limit changes) | `Rules.DefinitionValidator.Actions.cs`, `OperationsStore` rule paths, rule DTOs/UI, tests. |
| Reporting | Report failure event recursion (R8/S6) | #1130 §4.3/§7.1: terminal outbox failure creates Operations exception work item and safe audit event. | **Amend.** `CreateWorkItem` defaults `writeBusinessEvent: true`; event-triggered report rules can react to their own failure event. | Create failure work items with `writeBusinessEvent: false` or filter report-generated events; add recursion test. | No | `OperationsStore.CreateWorkItem` call, event rule tests. |
| Reporting | Trigger service ownership (R11) | #1130 §3.2: Reporting owns `ReportTriggerService`; host implements trigger service and validation adapter. | **Clarify.** Existing generation/authority lives in `App/Web/Reporting` while `StoryForge.Reporting` holds store/domain contracts; ownership affects dependency direction. | Make `ReportTriggerService` a host service over a narrow Reporting store/contract (consistent with current code), or define explicit Reporting ports; state where tests live. | No | Host/Reporting service placement and test layout. |
| Reporting | Workflow step outputs and runtime handler (R10/X1) | #1130 §5.4 queues a job and returns safe ids; #1148 issue body promises artifact references and runtime alignment. | **Amend.** Design intent is clear, but issue scope contradicts it; Python handler/test update is mandatory unless explicitly excepted. | Amend #1148 scope to queued-job outputs only; require fail-closed runtime handler via shared seam; update docs/help that next step does not get report bytes. | Yes (issue scope) | #1148 issue body, host step, runtime handler/test, UI help. |

| Dated/Calendar | Report schedule occurrence algorithm and duplicate source (D1/S8) | #1131 §4.4/§5.2: scheduled/due triggers, start from current slot/next due, running recurring shows next slot after completion; #1130 §5.3/§11 #1152. | **Amend.** `ClaimNewSlot` advances `next_due_at` and stores current slot in `claimed_scheduled_for` while status is `due`; running retains next slot. Existing `CalendarAutomationTriggerEntryProvider` projects all Operations time triggers with only `operations.rules.read`. | Define exact occurrence algorithm including `claimed_scheduled_for`, due/running and catch-up policies; exclude report-action rules from generic provider (or make one provider authoritative); require both permissions; tests for duplicates/state/DST. | Yes | `OperationsStore.ListCalendarTriggers`, `CalendarOperationalProviders`, new owner read port, calendar contract/UI tests. |
| Dated/Calendar | Owner read contracts and project filtering (D2) | #1131 §4.1–§4.4/§5.3 names report schedule port only; providers call owner modules; projectId filter. | **Amend.** No named read interfaces/methods for milestones, targets or approval deadlines; existing operational base returns empty for any projectId; `ListPendingApprovals` is project-only; 300 ms provider timeout/caps need query design. | Define bounded owner read interfaces/methods for all four sources with org/project/visibility/range/asOf/limit; resolve permitted projects before query; specify report project scope from rule action; test cross-org/hidden/archived/timeout. | Yes | Project/Workflow/Operations read methods, `CalendarDatedRecordProviders`, permission and query tests. |
| Dated/Calendar | Project subresource idempotency (D3) | #1131 §4.1/§4.2/§6.1 requires `Idempotency-Key` and `If-Match`; claims project convention. | **Amend.** `ProjectEndpoints` has ETag/`If-Match` but no idempotency; `UseIdempotency` covers only POST runs/projects with in-memory store; audit rollback for subresources unspecified. | Either add durable project-subresource idempotency with key scope/fingerprint/replay/conflict/retention, or change contract to ETag-only; define audit rollback for create/update/delete. | Yes | Project endpoints/store, idempotency store/retention, audit rollback, tests. |
| Dated/Calendar | Backup overwrite and old-schema restore (D4/X3) | #1131 §8.2 adds new tables to `ProjectBackup.ProjectTables`; says missing target gets archive table definition and constraints. | **Amend.** Overwrite deletes hard-coded tables only, leaving stale new rows; export uses `CREATE TABLE ... AS SELECT`, so restored table has no PK/unique/check/index. | Add new tables to overwrite delete list in dependency order; create new tables through explicit schema/migration rather than archive CAS; test overwrite, old DB/new archive and full-instance restore. | Yes | `ProjectBackup.cs`, `runs.db` migrations, backup tests. |
| Dated/Calendar | Deliverable target eligibility and produced status (D5) | #1131 §4.2/§5.2: target attaches to declared published workflow output; UI one control per declared row; `produced` from “latest validated project artifact.” | **Amend/Clarify.** UI derives deliverables from runs and returns empty when `runs.length === 0`; no `validated` artifact status exists; reporting provider requires matching runs. | Decide whether targets are allowed before first run; if yes extend owner UI/read query to published outputs; replace “validated” with exact existing resolution/status rule; align calendar produced status. | Yes | Project reads/UI/deliverable mapping, calendar projection, tests. |
| Dated/Calendar | Approval round model for synthetic history (D6) | #1131 §4.3 inserts `approval_rounds` row on waiting, closes on `RecordApproval`; change request opens later round. | **Amend.** Existing `ApplyChangeRequest` inserts synthetic `changes_requested` system rows and selects round with `NextApprovalRound`; design does not say which rows open intervals or whether close+transition is atomic. | Define one row per pending gate interval with explicit round mapping; synthetic history rows do not open intervals; define transaction boundary and tests for change requests/old runs. | Yes | `WorkflowRunStore`/`WorkflowRunService` approval lifecycle, migrations, tests. |
| Dated/Calendar | Time-zone/overdue wording and record path (D7) | #1131 §4.3 says `dueTimeZone` is used for “display/overdue day semantics”; overdue elsewhere is `due_at < now`. | **Clarify.** Overdue must be instant-based; `ProjectPendingApprovalRecord` is actually in `StoryForge.Core/Projects/ProjectSettings.cs`, not another path. | State overdue is `due_at < now/asOf`; zone controls display/calendar day placement only; fix path reference; test DST/null due. | No | Documentation/test wording. |
| Dated/Calendar | Calendar OpenAPI/defaults/permissions/URL encoding (D8) | #1131 §5.1–§5.4 lists TS API types and UI labels; source option for report schedules uses `reporting.read`; table shows unescaped deep-link templates. | **Amend/Clarify.** Existing `openapi.app.json` enum and API tests assert six sources; default source lists use `All`; report schedule read requires `reporting.read` plus `operations.rules.read`; existing providers URL-escape ids. | Add OpenAPI/generated types/test updates; decide default-on vs opt-in; require both permissions for UI option; URL-encode ids; test cross-org and permission cases. | Yes (default source/permissions); no for escaping | OpenAPI, generated C#/TS types, calendar API/UI tests, provider permission code. |
| Dated/Calendar | Read-only calendar/notification/retention boundary (D9) | #1131 §1/§5/§7/§8: display-only, no reminders, owner records additive, calendar no schedule store. | **Accept.** Matches existing calendar read-only provider pattern and local-first constraint; no duplicated source of truth. | Keep as written; ensure owner rows survive archive with explicit overwrite rules (D4). | No | No new calendar schema or notification worker. |
| Email | Host module/DB boundary and provider order (E0) | #1133 §3.2/§3.4/§3.5: `StoryForge.Email`/`email.db`, local SMTP/IMAP first, Gmail/Graph optional off by default, mailbox system of record. | **Accept.** Matches Calendar/Webhooks module pattern, vault names and host-owned boundaries; keeps default install free. | Keep; fix gates/details in E1–E15. | No | New module/database, host layer, vault routes, backup/purge hooks. |
| Email | Self-send loop prevention (E1/S9) | #1133 §7.2/§7.4/§9: sender allowlist, receipt dedupe; issue #1159 requires never retrigger from StoryForge sent mail. | **Reject missing control / Amend.** No marker or sent-message suppression; polling can ingest own sent mail or forwards; infinite loops. | Add host-only sent marker and record outbound provider/RFC message ids; suppress before mapping; define forward/alias limits; add loop tests to #1156/#1159. | Yes | Outbound send metadata, inbound filter/receipt logic, provider adapters, tests/docs. |
| Email | Send handoff crash/lease state (E2/S10) | #1133 §4.2/§6.4: outbox status `pending/dispatching/succeeded/failed/unknown`, lease 2 min, timeout ambiguous -> unknown. | **Amend.** No persisted handoff phase; lease-expired `dispatching` row recovery is undefined and may retry after provider acceptance. | Persist handoff phase/time; only pending auto-retries; lease-expired after possible handoff becomes `unknown` and opens exception; add crash-at-each-phase tests. | Yes | `email_send_outbox` schema, dispatcher state machine, provider result mapping, tests. |
| Email | Post-handoff audit failure (E3/S11) | #1133 §4.3/§6.5: mandatory audit preflight; background audit failure fails send/trigger visibly. | **Reject reuse of webhook rollback / Amend.** Webhooks reset succeeded delivery to pending on audit failure; doing that for email sends duplicates a handed-off message. | Preserve accepted send state after handoff; record audit-gap diagnostic/non-retryable exception. Preflight remains mandatory for approval/queue mutations. Define separate batch audit path. | Yes | Audit handling in send worker, exception model, tests. |
| Email | Approval expiry versus immutable decision (E4/S20) | #1133 §4.2/§6.3: unique decision per draft version; expired queued approval “needs a new approval.” | **Amend.** A second approval for same version violates unique decision; expiry transition/cancellation also needs exact state. | Recommended: expired/cancelled approval consumes the draft version; require new draft version and new approval. Or redesign approval keyed by send/attempt; choose one and test. | Yes | `email_draft_approvals` constraint/state machine, UI flow, tests. |
| Email | Draft project scope and project grants (E5) | #1133 §4.2/§5.1/§6.3/§6.4: `email_drafts.project_id` nullable; grants per connection+project, no implicit all-project grant; approval requires project grant. | **Amend.** A null-project draft cannot satisfy active project grant; org-scoped send behavior undefined. | Recommended: make `project_id NOT NULL` in first slice and require active project grant for every draft/send. If org drafts are needed, define explicit org-level grant and checks. | Yes | Schema/API/UI/provenance and authorization tests. |
| Email | RBAC matrix, approval lifecycle and offboarding (E6/S20) | #1133 §6.3/§6.4/§8.1: `email.send` human-only, `email.read` “Viewer where appropriate”; cancel uses `email.send` or owning `email.write`; dispatch rechecks connection/grant/project/workflow/service. | **Amend/Clarify.** Role sets and `ProjectScoped`/`OrganizationScoped` are not exact; self-approval multi-user undecided; dispatch does not recheck approver active/`email.send`; cancel/retry wording inconsistent. | Provide exact permission×role×scope matrix and role builder/route policies; decide self-approval for multi-user; recheck approver active/permission at dispatch or define immutable approval; reconcile cancel/retry authority. | Yes | `RbacCatalog`, route policy, domain checks, UI, tests. |
| Email | Inbound sender authentication (E7/S12) | #1133 §7.2/§9: allowlist addresses/domains; no SPF/DKIM/DMARC claim for arbitrary mailboxes; allowlist + provider auth boundary. | **Reject allowlist-as-authentication / Amend.** Forged From from allowlisted domain passes and starts workflow under service identity. | Treat allowlist as routing only; require provider-verified authentication evidence where available, trusted relay or quarantine/approval for high-privilege workflows; record explicit accepted risk and least-privilege bindings. | Yes | Inbound binding validation/auth policy, provider evidence mapping, workflow privileges, tests/docs. |
| Email | Inbound binding/cursor/dedupe identity (E8/S13) | #1133 §4.2/§7.4: cursor per connection+mailbox; receipts dedupe by connection+provider message id; bindings unique only org+name. | **Amend.** Two bindings on one mailbox compete for one cursor/receipt; one consumes before other; IMAP identity needs folder/UIDVALIDITY. | Enforce one active binding per connection/mailbox with one cursor in first slice, or move to per-binding ingestion with shared stage. Define canonical IMAP message identity and conflict/uniqueness tests. | Yes | Schema unique constraints/indexes, poller/dedupe logic, migration/tests. |
| Email | Trigger job schema and content retention (E9/S14) | #1133 §4.2/§7.5/§10.2: `email_trigger_jobs` fields lack mapped input; raw content only memory; mapped snapshot stored as trigger request. | **Amend.** Retry cannot start run after raw content discarded; schema has no `mapped_inputs_json`; mapped subject/body can persist in run snapshots. | Add bounded `mapped_inputs_json` in trigger job (like webhook inbound triggers), written atomically/purged; state mapped fields follow trigger/run retention; bound/exclude body mapping if unacceptable. | Yes | `email_trigger_jobs` schema, worker retry, retention/redaction tests/docs. |
| Email | Inbound fetch/attachment bounds (E10) | #1133 §7.3/§7.4: parser memory bounds; attachments never downloaded; maxMessageBytes before parse. | **Clarify/Amend.** IMAP full MIME fetch can download large attachments; provider field/part selection and size preflight are unspecified. | Specify provider-specific safe fetch (IMAP RFC822.SIZE/BODYSTRUCTURE, allowed text parts; Gmail/Graph metadata/body parts), reject oversize before body download; streaming/byte tests. | No (contract detail after approval) | `IEmailProvider` fetch contract, local adapter, fake servers/tests. |
| Email | HTML drafts and sanitizer (E11) | #1133 §6.1/§9/§12: optional HTML “sanitized or rejected”; no sanitizer dependency exists. | **Amend/Defer.** Unresolved first-slice behavior; active content/tracking/MIME injection risk. | Recommended: plain-text only in first slice; reject `body_html` until an approved sanitizer dependency/tests exist. Define filename/display-name control-character rejection and MIME encoding. | Yes (if HTML wanted now) | Draft schema/validator/API/UI, dependency review if later HTML. |
| Email | Durable idempotency, cleanup and old archive/reset (E12/X3) | #1133 §4.2 calls `email_idempotency` optional; §10.2 defines retention; §4.4 lacks reset-owner/old-archive rule; no loop named for cleanup/approval expiry. | **Amend.** Host idempotency is in-memory and only two routes; cleanup/24h approval expiry need owner/loop; old archive and owner reset behavior missing. | Make durable module idempotency required or explicitly define routes/constraints; run cleanup/approval expiry in existing host startup/periodic loop with bounded batches; add reset-owner/purge, old archive -> empty `email.db`, backup tests. | Yes | Schema/idempotency/retention loop, lifecycle/reset, backup tests. |
| Email | 7-day failed-retry window (E15) | #1133 §6.4/§10.2: failed send retry only until 7 days after failed; content purged then; `email.send.retry_expired`. | **Accept.** Consistent with 7-day content purge and 30-day metadata; no new approval needed inside window. | Keep 7 days for first slice; document rationale and config policy; test before/after window. | No | No change; add tests/docs. |
| Email | OAuth state, consent wording and evidence paths (E13) | #1133 §2/§5.2: state bound to provider/redirect; paths `Web/Security/RbacCatalog.cs`, `App/Audit/AuditContract.cs`; Microsoft admin consent wording. | **Clarify.** Existing `CalendarOAuthStateStore` is in-memory, has no provider field and `TryConsume` does not recheck redirect; paths are wrong; provider consent rules vary. | Define separate email OAuth state with provider/redirect/org/atomic consume and single-process limit; fix paths; phrase Microsoft consent as tenant-policy-dependent and Google verification as scope/deployment-dependent. | No | OAuth state store/routes, docs path fixes, external acceptance wording. |
| Email | Mail/MIME library and licence prerequisite (E14) | #1133 §3.4/§12.1: local adapter includes TLS, auth, MIME, IMAP cursors; estimate 1.5–2.5 PM; no library named. | **Defer/External.** No SMTP/IMAP/MIME library exists in app; `System.Net.Mail` is not a modern IMAP/MIME foundation; licence/SBOM and estimate need evidence. | Before #1156 choose and licence/SBOM-review a mail/MIME library or bounded implementation; record fake-server strategy and revise estimate; decide HTML sanitizer separately. | Yes (dependency/licence) | `StoryForge.Email` dependencies, lock/SBOM, adapter/tests, estimate. |

| Databases | Host module/DB boundary and SQLite-first (DB0) | #1134 §3.2/§4/§7: separate `StoryForge.Databases`/`databases.db`, SQLite first, optional PostgreSQL/SQL Server, vault credentials, saved parameterized queries. | **Accept.** Matches existing module pattern, local-first constraint and existing `Microsoft.Data.Sqlite`; no result table or generic SQL endpoint. | Keep boundary and optional adapter gates; fix security/enforcement and lifecycle gaps below. | No | New module, host layer, vault namespace, backup/purge hooks, architecture tests. |
| Databases | SQLite relation allowlist/authorizer (DB1/S15) | #1134 §5.3/§8.1/§12/§15.2: database role primary; SQLite `Mode=ReadOnly`/`query_only`; parser resolves allowed relations where possible; role authoritative if unresolved. | **Reject role assumption / Amend.** SQLite has no database role; read-only mode does not restrict relation reads; views/CTEs/subqueries can reference non-allowlisted tables. | Add a SQLite authorizer callback or equally strong hard relation/function allowlist; validate view base relations or disallow views; deny unresolved references and side-effect pragmas/functions; tests for view/subquery/CTE. | Yes | SQLite adapter, policy validator, authorizer tests, #1161 scope. |
| Databases | SQL parser/dialect/function policy (DB2/S15) | #1134 §5.3/§7.2/§15.1–§15.4: reject multi-statement/DML/DDL/comments/dialect keywords; conservative fail closed; no parser dependency named. | **Amend.** Repository has no SQL parser; grammar/placeholder syntax and allowed functions/side effects per dialect are unspecified; PostgreSQL/SQL Server functions can consume resources or mutate session state. | Name parser dependency or bounded grammar per engine with licence/SBOM review; define statement forms, CTE/subquery/comment handling, placeholders, function/expression allowlist and fail-closed behavior when unresolved. | Yes | Dependency/licence/SBOM, validator implementation, adapter placeholder bindings, dialect tests. |
| Databases | Network DNS pinning and blocked address forms (DB3/S16) | #1134 §5.1/§8.2/§12: allowlist addresses, re-resolve; if driver cannot separate TLS server name, document residual DNS-rebinding window; IPv4-mapped/6to4/Teredo always blocked; reuse `PublicWebhookPolicy` classification. | **Reject residual window / Amend.** `PublicWebhookPolicy.IsPublicAddress` maps IPv4-mapped IPv6 to IPv4 and accepts public mapped forms; a documented rebinding window is a live credential/read boundary, not just a note. | Require pinned allowed address (or IP-literal host with matching certificate) and fail closed when adapter cannot pin; implement database-specific classifier for mapped/6to4/Teredo; tests for DNS change/mapped addresses. | Yes | Network adapters/egress policy, resolver/pinning tests, #1162/#1163 scope. |
| Databases | Private network and SQLite root authority (DB4/S17) | #1134 §5.1/§8.1/§8.2/§9.4: `allowPrivateNetwork`/`allowedAddresses` connection fields; UI opt-in; one operator `Database:SqliteRoot`; files relative. | **Reject tenant-controlled private access / Amend.** Organization manager can enable private addresses and select paths under one global root; no organization-exclusive root policy. | Operator defines global/per-org allowed roots, targets and private ranges; organization chooses only approved targets. If deferred, scope explicitly to single-operator local install and state SaaS prerequisite. | Yes | Config/policy schema/UI, path ownership checks, cross-org tests/docs. |
| Databases | Query version pinning and ETag concurrency (DB5) | #1134 §4.2/§5.2/§9.3: version contains connectionId/optional projectId; published version immutable; query has ETag/If-Match. | **Amend.** `database_saved_query_versions` row lacks connection_id/project_id and version/concurrency fields; parent query connection/project could change after publish; no concrete triggers/constraints. | Pin connection_id and project_id on published version (or freeze query-level values after first publish); add version token/ETag and SQLite triggers/CHECKs; test retarget/edit denial. | Yes | `databases.db` schema/migrations, query service, API/ETag, tests. |
| Databases | Workflow step principal precedence and lifecycle (DB6/S4/X1) | #1134 §10/§15.5: `WorkflowRunService` gets host-step seam; reconstruct run owner/automation principal; requires `databases.execute`; re-check each attempt. | **Amend.** Existing service hard-codes approval and has no seam; design does not define precedence when both human initiator and executing service/agent exist, agent handling, or StartStep/FinishStep/artifact/lease integration. | Use shared host-step interface (X1); define principal precedence and agent denial; specify step lifecycle/output/diagnostic/retry/audit and runtime compatibility bypass; tests for human/service/agent/lease loss. | Yes | Conductor host-step integration, database executor, workflow tests. |
| Databases | Workflow sensitive data and output exposure (DB7/S18) | #1134 §5.2/§7.3/§10/§11/§12: restricted columns never returned; confidential allowed in workflows; outputs stored in run outputs under run retention. | **Amend.** Workflow path has no sensitivity grant/filter; project run readers can see rows without `databases.execute`; labels are manager-declared; no output-visibility contract. | First slice restrict workflow-use queries to public/internal columns, or require explicit confidential grant/redaction and define run-output visibility/audit; document label caveat; tests for restricted/confidential leakage. | Yes | Query policy/projection, workflow output schema/retention, permission tests, UI/docs. |
| Databases | Reporting provider catalog, permissions and types (DB8/S15/X2) | #1134 §11/§15.6: providers `database.<queryId>`, catalog metadata, `ReportValueTypes`, reporting permissions + `databases.execute`; descriptor hash. | **Amend.** Static catalog/`ReportBinding` lack provider version/hash; existing reporting authorizer/worker require `operations.read`/`project.read` in addition to reporting permissions; `timestamp`/`date_time`, 20-param/string mapping and pre-projection cap unspecified. | Implement X2 dynamic catalog/provider contract; persist provider version+descriptor hash; publish exact permission matrix preserving existing reporting checks; add type/parameter mapping table, 20-param/string cap and pre-projection >20k failure; tests. | Yes | Reporting publication/catalog/preview/store/authorizer, database provider adapter, schema/binding migration, tests. |
| Databases | #1160/#1161 verify/schema boundary and UI slice (DB9) | #1134 §9.3/§9.4/§15.1: #1160 includes verify/schema routes and minimal UI/API-first; says no engine execution beyond policy hooks, SQLite execution belongs to #1161. | **Amend.** Verify/schema must open a database; #1160 cannot complete routes without adapter execution; UI slice ambiguous. | Assign route/model/policy contracts and explicit fail-closed unavailable behavior to #1160; assign SQLite verify/schema execution to #1161 and network execution to #1162/#1163; decide minimal UI vs API-first explicitly. | Yes | #1160/#1161/#1162/#1163 scope, adapter hooks/tests, UI scope. |
| Databases | Reset-owner, restore state and old archive (DB10/X3/S21) | #1134 §4.3/§4.4/§15.1: org removal purge + vault cleanup; full-backup restore; network connections disabled until vault available and credentials resolve. | **Amend.** No `--reset-owner` purge or vault cleanup; ordering relative to org lifecycle not exact; restore wording could auto-enable connections; old archive behavior not stated. | Add reset-owner purge/vault cleanup; define vault removal before row purge and partial-failure behavior; restore leaves connections `disabled`/unverified until explicit verify; old archive -> empty `databases.db`; partial backup excludes it; tests. | Yes | `WebCommand`, lifecycle endpoints, backup/restore, vault adapter, tests/docs. |
| Databases | Parameter/type/DDL contract details (DB11) | #1134 §4.2/§5.2/§7.2/§7.3: timestamp type, named placeholders `:name`, table keys/constraints. | **Clarify.** Mapping `timestamp` to `ReportValueTypes.DateTime`/`date_time`, per-engine placeholder spelling, pre-projection cap and exact DDL constraints/triggers are left to implementation. | Add explicit mapping table, per-engine placeholder contract, pre-projection rejection rule, concrete DDL constraints/triggers and architecture-boundary tests. | No | Implementation detail after contract; may adjust schema/tests. |

## 7. Recommended amendments to the four design records

None of these changes has been applied to the proposed records. Amend the
records only after approval; update child issue bodies after record approval,
as the existing workflow requires.

### 7.1 `docs/design/report-generation-triggers.md` (#1130)

| Section | Required amendment | Matrix rows |
| --- | --- | --- |
| §3.2 | State that `ReportTriggerService` is a host service over narrow Reporting store/contracts (or define explicit Reporting ports), consistent with `App/Web/Reporting`; remove the “Reporting owns / host implements” ambiguity. Mention the shared host-step contract for the workflow step. | R11, X1 |
| §4.1, §5.4 | Require an active human `InitiatedByUserId` **and** null `ExecutingServiceIdentityId`/`ExecutingAgentId` for `report.generate@1.0.0`; refuse service-token/agent-started runs even with a delegating user. State that the step returns a queued job/safe ids, not artifact/document bytes, and align the issue/UI text. | R2, R10 |
| §4.2, §6.2 | Change `source_version` to a value accepted by the reporting audit validator (for example `id:version` or an explicit safe-token rule), or extend the validator with a documented safe format. Add exact allowlists for `report.cleanup.completed` metadata and for rejected-trigger metadata; give `report.trigger.rejected` a durable audit path that does not require the existing non-null `generation_id` outbox column (or add a dedicated rejected-trigger audit outbox/table). | R6 |
| §4.3, §7.1, §7.2 | Add reconciliation with Reporting by trigger/request key before an Operations outbox row becomes terminal `failed`; if Reporting has the job, mark dispatched. Specify that failure work items created from report outbox failures use `writeBusinessEvent: false` (or otherwise cannot feed event rules). Define one safe authority refusal code/status/retry rule across rule precheck and outbox dispatch. | R7, R8, R3 |
| §4.5 | Replace “existing module purge contracts” and “reset clears both databases” with concrete work: add `ReportingStore.PurgeOrganization`/`PurgeAllData` (or explicitly state retention), wire cleanup into organization removal and owner reset, and include `operations_report_outbox`, `rule_runs` and `rule_run_actions` in Operations purge. State what survives organization removal vs owner reset. | X3, R5 |
| §5.3, §8.3, §11 | State the exact `report.generate` action shape and whether `inputs` is allowed for it; use the existing 16-input limit or explicitly raise it. Name validator changes, scalar conversion, authority column insert/read paths, rule DTO/UI fields. Decide whether a rule may mix `report.generate` with other actions; if mixed rules are allowed, define whole-run denial behavior; if not, reject them at validation. | R3, R9 |
| §5.3, §11 | Coordinate with #1131/#1152: report-action rules must be excluded from the existing generic `automation_trigger` calendar provider (or one provider must be authoritative), and `report_schedule` must require `reporting.read` plus the Operations read permission. | D1/S8 |
| §5.4, §11 (#1148) | Require the shared host-step contract from X1 and a fail-closed Python handler/test update unless the handler test is explicitly changed. Add `report.generate` step-refusal tests for service/agent runs, old/new attempt keys and missing authority. | X1, R2, R10 |
| §6.4, §8.1, §8.5 | Choose organization-scoped cleanup versus host-operator-only global maintenance. If organization-scoped, add `CleanupExpiredSnapshots` overload/query by organization; do not expose global cleanup through a tenant manager route. Define persisted cadence or once-per-process behavior, startup timing, bounded work, CLI audit behavior and idempotency. | R5 |
| §6.1, §7.3 | Keep the human-authority model but add blocked-rule/authority visibility and a documented handover flow. State the cancellation policy explicitly: either only the recorded human authority/initiator, or implement a new trigger-aware rule allowing any active human with `reporting.generate` on scope; define behavior after authority/initiative loss. | R1, R4 |
| §6.4, §7.2 | Document the cleanup/retention interaction: failed outbox rows clear parameters; pending rows retain them until dispatch; backup encryption covers pending outbox parameters; terminal failure does not retry directly. (Most of this is already present; ensure it agrees with reconciliation in §4.3/§7.2.) | R7 |
| §12 | Add reopen condition for dynamic provider/catalog or rule-mixing requirements if deferred; add operational handover to the human-authority risk text. | R1, X2 |

### 7.2 `docs/design/dated-source-records.md` (#1131)

| Section | Required amendment | Matrix rows |
| --- | --- | --- |
| §4.1, §4.2, §6.1 | Decide project-subresource idempotency: add durable `Idempotency-Key` support for milestone/target writes (scope, request hash, replay, conflict, retention) or change the contract to ETag-only. Specify audit rollback for create/update/delete. | D3 |
| §4.2, §5.2, §10 | Decide whether deliverable targets are allowed before the first run. If yes, extend the owner UI/read query beyond runs-derived rows; if no, validate only outputs present in project runs. Replace “latest validated project artifact” with the exact existing resolution rule (`ArtifactStatus` has no `validated` status) and align `produced` status with `ui/src/lib/deliverables.ts`. | D5 |
| §4.3 | Define `approval_rounds` as one row per pending gate interval with explicit round mapping; synthetic `changes_requested` system rows from `ApplyChangeRequest` do not open intervals. State whether close and run transition share a transaction and test change requests, multiple gates, restart and old runs without rounds. | D6 |
| §4.3 | State overdue is an instant comparison (`due_at < now/asOf`); `dueTimeZone` controls display/calendar day semantics only. Fix `ProjectPendingApprovalRecord` path to `StoryForge.Core/Projects/ProjectSettings.cs`. | D7 |
| §4.4, §5.2 | Replace the wrong due/running narrative with the real trigger lifecycle. Define occurrences from `claimed_scheduled_for` and `next_due_at`, including `due`, `running`, `scheduled`, catch-up policies and one-shot completion; do not claim `next_due_at` is set after completion. Define `projectId` matching from the report action target and exclude report-action rules from `automation_trigger` (also update #1130 §5.3/#1152). | D1 |
| §4.1–§4.4, §5.3 | Name bounded owner read interfaces/methods for milestones, targets, approval deadlines and report schedules, including organization/project/visibility/range/asOf/limit. Do not inherit the Operations base’s unconditional project-filter exclusion. Specify visibility filtering before provider results and tests for cross-org, hidden/archived projects, 300 ms timeout and caps. | D2 |
| §5.1–§5.4, §10 (#1153) | Add `openapi.app.json`, generated C#/TS model and existing calendar API test updates for four new source types. Decide whether new overlays are default-on or opt-in; require both `reporting.read` and `operations.rules.read` for the report schedule filter; require URL-encoded deep-link ids. | D8 |
| §8.2 | Add new tables to `ProjectBackup` overwrite delete list in dependency order, and do not rely on `CREATE TABLE ... AS SELECT` archive definitions for constraints/indexes. Create new tables through explicit schema/migration on restore; add old-database/old-archive/overwrite/full-instance tests. | D4, X3 |
| §8.1 | State what happens to milestone/target/approval rows on organization removal and owner reset; align with the cross-module lifecycle contract without claiming project data is purged if product policy keeps it. | X3 |

### 7.3 `docs/design/email-integration.md` (#1133)

| Section | Required amendment | Matrix rows |
| --- | --- | --- |
| §2, §5.2 | Correct evidence paths to `dotnet/src/StoryForge.App/Security/RbacCatalog.cs` and `dotnet/src/StoryForge.App/Audit/AuditContract.cs`. Define a new email OAuth state record with provider, redirect URI, user/organization and atomic single-use consume; state the single-process limitation of the current Calendar pattern and future shared-state requirement. Phrase Microsoft admin consent as tenant-policy-dependent and Google verification as scope/deployment-dependent. | E13 |
| §4.2, §4.4 | Require mapped input storage in `email_trigger_jobs` (for example bounded `mapped_inputs_json`) with purge; remove the false “raw content only in memory” claim or distinguish raw MIME from mapped fields persisted in trigger/run retention. Fix nullable `project_id` by making it `NOT NULL` in first slice or defining an explicit organization grant. Make `email_idempotency` required (or state exactly which routes do not need it). Add reset-owner, old archive and partial-backup rules. | E9, E5, E12, X3 |
| §4.2, §6.4 | Add persisted handoff phase/time to `email_send_outbox`; define lease-expired `dispatching` recovery: only pre-handoff rows retry, post-handoff uncertain rows become `unknown` and open one exception. Add crash tests at each phase. | E2 |
| §4.3, §6.5 | Separate pre-handoff and post-handoff audit failure. Never reset a provider-accepted send to pending/retry because audit failed; keep accepted state and create an audit-gap diagnostic/non-retryable exception. Keep mandatory preflight for approval/queue mutations. | E3 |
| §4.2, §6.3 | Resolve approval expiry versus unique decision per draft version. Recommended: an expired/cancelled approval consumes that draft version; require new draft version and new approval. Or redesign approval keyed by send/attempt. | E4 |
| §6.3, §6.4, §8.1 | Give exact permission×role×scope matrix and role-builder/route policies (`ProjectScoped`/`OrganizationScoped` included). Decide self-approval in multi-user organizations; recheck approver active/`email.send` at dispatch or state approval immutability; reconcile cancel authority (`email.send` vs owning `email.write`) and failed-send retry authority. | E6 |
| §7.2, §7.4, §9, §12 (#1159) | Add host-only sent marker and record outbound provider/RFC message ids; suppress StoryForge-originated messages before mapping. Define forwarding/alias limits and add loop tests. | E1/S9 |
| §7.2, §9 | Treat allowlist as routing, not authentication. Require provider-verified authentication evidence where available, a trusted relay or quarantine/approval for high-privilege workflows; record explicit accepted risk and least-privilege bindings. | E7/S12 |
| §4.2, §7.4 | Resolve multiple bindings on one mailbox: one active binding per connection/mailbox with one cursor in first slice, or per-binding ingestion with shared stage. Define IMAP canonical identity (folder/`UIDVALIDITY`) and uniqueness/conflict tests. | E8/S13 |
| §7.3, §7.4, §12 (#1156) | Specify provider-safe fetch limits (IMAP size/BODYSTRUCTURE and allowed parts; Gmail/Graph metadata/body selection; reject oversize before body download; no attachment bytes). Add oversized attachment/malformed MIME tests. | E10 |
| §6.1, §9, §12 (#1155) | Choose plain-text only for first slice and reject `body_html` until an approved sanitizer dependency exists; define filename/display-name control-character rejection and MIME header encoding. | E11 |
| §3.4, §12.1 | Before #1156, select and licence/SBOM-review a mail/MIME library or bounded implementation; record fake-server strategy and revise estimate. Decide HTML sanitizer dependency only if HTML is approved. | E14 |
| §10.2 | Attach retention cleanup and 24-hour approval expiry to an existing host startup/periodic loop with bounded batches and organization/exception rules; do not leave the execution loop unnamed. | E12 |
| §6.4, §10.2 | Keep the 7-day failed-retry window, document its rationale and configuration policy, and test before/after expiry. | E15 |

### 7.4 `docs/design/read-only-databases.md` (#1134)

| Section | Required amendment | Matrix rows |
| --- | --- | --- |
| §5.3, §8.1, §12, §15.2 | Replace the SQLite “database role is primary” claim with a concrete SQLite authorizer callback or equally strong relation/function allowlist. Validate view base relations or disallow views; deny unresolved relations, `ATTACH`, `PRAGMA`, `load_extension`, temp objects and side-effect functions. Add tests for view/subquery/CTE reads. | DB1/S15 |
| §5.3, §7.2, §12, §15.1–§15.4 | Name the SQL parser dependency or bounded grammar per engine (with licence/SBOM review). Define allowed statement forms, CTE/subquery/comment handling, placeholder spelling per dialect, allowed functions/side effects, and fail-closed behavior for unresolved references. | DB2 |
| §5.1, §8.2, §12, §15.3–§15.4 | Remove the residual DNS-rebinding allowance. Require pinned allowed address or IP-literal host with matching certificate; fail closed when driver cannot pin. Use a database-specific classifier for IPv4-mapped/6to4/Teredo instead of claiming `PublicWebhookPolicy` blocks mapped forms. Add DNS-change tests. | DB3/S16 |
| §5.1, §8.1, §8.2, §9.4 | Split operator policy from tenant connection settings: host operator defines allowed SQLite roots, network targets and private ranges; organization selects only approved targets. If deferred, scope explicitly to single-operator local install and state SaaS prerequisite. | DB4/S17 |
| §4.2, §5.2, §9.3 | Pin `connection_id` and `project_id` on published query versions (or make them immutable after publish); add version/ETag concurrency and concrete DDL constraints/triggers; add tests for retarget/edit denial. | DB5 |
| §10, §15.5 (#1164) | Use the shared host-step contract (X1). Define principal precedence when human initiator and executing service/agent coexist, agent policy, `StartStep`/`FinishStep`/artifact/lease lifecycle, runtime compatibility bypass, diagnostics/audit/retry tests. | DB6/X1 |
| §5.2, §7.3, §10, §11, §12, §15.5 | Define workflow output sensitivity and visibility: recommended public/internal only in first slice, or explicit confidential grant/redaction plus run-output access contract; state labels are manager-declared; add leak tests. | DB7/S18 |
| §11, §15.6 (#1165) | Add X2 dynamic, organization/project/principal-aware reporting catalog/provider contract; persist provider version+descriptor hash; publish exact permission matrix preserving existing reporting `operations.read`/`project.read` checks; map `timestamp`/`date_time`, 20-param/string cap, pre-projection >20k failure; tests. | DB8/X2 |
| §9.3, §9.4, §15.1, §15.2 | Fix #1160 scope: it owns route/model/policy contracts and explicit unavailable behavior, not engine execution. Assign SQLite verify/schema execution to #1161 and network execution to #1162/#1163; decide minimal UI vs API-first explicitly. | DB9 |
| §4.3, §4.4, §15.1 | Add `--reset-owner` purge and vault cleanup; define vault-before-row purge ordering and partial-failure behavior; restore leaves connections `disabled`/unverified until explicit verify; old archive -> empty `databases.db`; partial backup excludes it; tests. | DB10/X3 |
| §4.2, §5.2, §7.2, §7.3 | Add parameter/type mapping table (`timestamp` vs `date_time`), per-engine placeholder contract, pre-projection cap rule, concrete DDL constraints/triggers and architecture-boundary tests for `StoryForge.Databases` and `databases.db`. | DB11 |

### 7.5 Cross-design amendments outside the four records

- Add the shared host-step seam contract owner/issue and update #1148 and
  #1164 (X1). Do not create a new issue yet; record the prerequisite in the
  approved amendment and decide whether #1148 implements it first or a later
  approved prerequisite owns it.
- Update all affected child issue bodies after record approval (dependency
  corrections, human authority wording, queued-job outputs, calendar duplicate
  filtering, email loop/no draft-provider scope, database parser/host-step
  prerequisites). See §8.
- Amend `docs/design/architecture.md` §4.5 “Distributed deployment” and
  §11.2 “Service lifetimes”, plus `docs/operator-guide.md` §“Known limits”,
  to state the single-host first-slice limits (in-memory idempotency/OAuth
  state, per-host workers/cleanup) and shared-state prerequisites for future
  multi-instance/SaaS operation (X5). Record operator policy boundaries in
  the same operator-guide section when DB4 is approved.

## 8. Implementation readiness and dependency assessment

No child issue is ready to start before the parent record is approved. The
status below is **after approval of the parent record** and assumes the
recommended amendments are applied first.

| Child | Readiness after approval | Blocking decisions / missing acceptance criteria | External prerequisite | Rework risk |
| --- | --- | --- | --- | --- |
| #1146 trigger provenance, idempotency and retention | **Blocked by design decisions** | R1/X3 lifecycle and Reporting purge; R5 cleanup scope/API; R6 audit token/event/outbox; R4 cancellation; migration-count and trigger backup/purge tests; issue body should remove “automation identity” and extend-record wording where it conflicts with the separate trigger table. | None | High if started before purge/audit/cleanup contract; schema and audit tests will change. |
| #1147 Operations report rule action | **Blocked by design decisions** | R3/S4 mixed-action and denial semantics; R7/S5 terminal outbox reconciliation; R8/S6 failure event recursion; R9 action inputs/validator/DTO/authority insert; X3 Operations purge list. Issue body needs human authority wording. | None | High; rule catalogue/validator and Operations outbox migrations are central. |
| #1148 host-mediated report step | **Blocked by shared seam and identity decision** | X1 shared host-step contract; R2/S2 actual human check; R10 queued-job outputs vs issue body artifact-reference promise; Python handler/test update. | None | High; touches `WorkflowRunService` and runtime contract tests. |
| #1149 Reporting trigger status/cleanup UI/API | **Blocked by #1146–#1148 and cleanup decision** | R5/S1 org-scoped vs host-global cleanup, cadence and audit; update issue dependency to include #1146; trigger DTO fields and audit metadata must match R6. | None | Medium-high; route permission and cleanup behavior will change. |
| #1150 milestones and deliverable targets | **Blocked by project/backup decisions** | D3 idempotency vs ETag; D4 overwrite/restore schema; D5 target eligibility and produced rule; D2 owner reads/bounds; missing acceptance criteria for idempotency, archive overwrite, old-schema restore. | None | Medium-high; schema and `ProjectBackup` changes if idempotency/restore fixed. |
| #1151 approval due metadata | **Blocked by approval-round decision** | D6 synthetic `changes_requested` mapping; D2 bounded cross-project read query; D7 instant overdue wording and record path; tests for reopened gates/old runs; missing acceptance criteria for round mapping. | None | Medium-high; `approval_rounds` lifecycle touches `WorkflowRunService`/store. |
| #1152 report schedule occurrences | **Blocked by #1130/#1147 and report-schedule model** | D1/S8 occurrence algorithm incl. `claimed_scheduled_for`, due/running/catch-up; duplicate `automation_trigger`/`report_schedule`; project scope from rule action; remove “paused” wording; permission matrix. | None | High; current text would produce wrong calendar entries and permission leak. |
| #1153 calendar overlay providers | **Blocked by #1150–#1152 and contract decisions** | D2 named owner read interfaces and visibility prefilter; D8 OpenAPI/generated types, defaults, URL encoding, UI permission; R/S8 duplicate source; missing acceptance criteria for new enum/default tests. | None | High; provider/API/UI/OpenAPI changes span modules. |
| #1154 email connection/consent/vault | **Ready after approval and clarifications** | E13 OAuth state provider/redirect binding; E6 exact RBAC matrix; X3 backup/purge/reset hooks; database path fixes. Issue body broadly aligned. | Gmail/Graph live OAuth only optional; local validation has no external prerequisite. | Medium; shared foundation, no provider send yet. |
| #1155 draft, approval and send queue | **Blocked by send/approval decisions** | E2/S10 handoff crash state; E3/S11 post-handoff audit; E4 approval expiry; E5/E6 project grant/RBAC/self-approval; E11 HTML; E12 durable idempotency/cleanup; issue scope confirms no declarative step. | None for deterministic local path. | High; send state machine and schema likely change. |
| #1156 local SMTP/IMAP adapter | **Blocked by mail dependency and fetch contract** | E10 safe fetch/attachment bounds; E14 mail/MIME library or bounded implementation, licence/SBOM; E1 loop marker/sent identity support; E2 pre/post-handoff classification. | Local mail server/credentials and internet deliverability (SPF/DKIM/DMARC) are external acceptance. | Medium-high; adapter contract and library choice affect tests/estimate. |
| #1157 optional Gmail API provider | **Blocked by #1155/#1156 contracts; external prerequisite** | E10 provider fetch bounds; E1 loop suppression; E13 precise scopes/consent. Issue body says draft/send/read; design prohibits Gmail draft creation and requires scope gate for inbound. | Google Cloud project, OAuth consent/verification, restricted-scope CASA if inbound, Workspace account/quotas/terms. | High if scope wording not fixed; external evidence cannot be claimed. |
| #1158 optional Microsoft Graph provider | **Blocked by #1155/#1156 contracts; external prerequisite** | E10 fetch bounds; E1 loop suppression; E13 consent wording. Issue body mentions application permissions/drafts; design restricts to delegated `Mail.Send`/`Mail.Read`, no application permissions/drafts. | Microsoft 365/Exchange licence, Entra app registration, tenant/admin consent, provider terms; personal Outlook deferred. | High if scope wording not fixed; external evidence cannot be claimed. |
| #1159 inbound ingestion and triggers | **Blocked by inbound security/schema decisions** | E1/S9 loop prevention; E7/S12 sender authentication; E8/S13 binding/cursor/dedupe; E9/S14 mapped input schema/retention; issue body mentions Operations events while design is workflow-only; scope updates needed. | Live mailbox/provider credentials and rate limits for external acceptance; deterministic fake path available. | High; schema, poller, dedupe, trigger worker and retention will change. |
| #1160 connection/query/security foundation | **Blocked by SQL/network/lifecycle decisions** | DB1 authorizer/SQLite relation policy; DB2 parser/function contract; DB3 pinning; DB4 operator policy; DB5 version/ETag; DB9 verify/schema scope; DB10 reset/restore; DB11 DDL detail. | None for foundation; optional driver licence/SBOM later. | High; foundation schema/policy sets the contract for all adapters. |
| #1161 SQLite adapter and runner | **Blocked by #1160 and SQLite enforcement decision** | DB1 SQLite authorizer/relation tests; DB2 parser/dialect; DB5 pinned version/connection; pre-projection cap; missing acceptance criteria for non-allowlisted relation/view reads. | None. | High if authorizer/parser not in adapter contract; otherwise medium. |
| #1162 optional PostgreSQL adapter | **Blocked by #1160/#1161 and network policy; external prerequisite** | DB2 dialect/function policy; DB3/DNS pinning; DB4 operator policy; DB5 pinning; DB6 placeholder rules. | Approved PostgreSQL client dependency + licence/SBOM review; live PostgreSQL instance evidence (deterministic tests use fakes). | High if DNS/pinning or parser not decided. |
| #1163 optional SQL Server adapter | **Blocked by #1160/#1161 and network policy; external prerequisite** | Same as #1162 plus SQL Server function/side-effect policy; DB4. | SQL Server driver/licence/SBOM; customer production licence; live SQL Server evidence. | High if pinning or parser not decided; optional scope can defer. |
| #1164 database query workflow step | **Blocked by shared host-step and output-policy decisions** | X1 shared seam; DB6 principal precedence/lifecycle; DB7 sensitive workflow output; DB9 #1160/#1161 boundary; missing acceptance criteria for principal and output policy; issue body says owner/automation checks, need exact rule. | None beyond #1160/#1161. | High; touches `WorkflowRunService` and run output storage. |
| #1165 saved queries as reporting providers | **Blocked by #1160/#1161 and reporting catalog decision** | X2 dynamic catalog; DB8 permissions/types/param mapping/descriptor pinning; DB7 sensitivity; issue scope must name `ReportPublicationService`, catalog endpoints, preview and binding changes. | None beyond #1160/#1161; optional engines add external data but not required for SQLite path. | High; reporting publication/preview/store changes. |

### 8.1 Dependency order and missing prerequisites

**Order that remains valid after amendments:** #1146 first; #1147 and #1148
can run in parallel after #1146 once the shared host-step seam is owned;
#1149 follows #1146–#1148; #1152 follows #1147 and the #1131 amendment;
#1153 follows #1150–#1152. For databases, #1160 first; #1161 second; #1162 and
#1163 are optional and depend on #1160/#1161; #1164 and #1165 depend on
#1160/#1161 and can run independently after the shared runner and reporting
catalog contracts exist. Email #1154 first; #1155 after #1154; #1156 after
#1154/#1155; #1157/#1158 after #1154/#1155 and the same shared send contract;
#1159 needs a provider adapter (local #1156 first).

**Missing prerequisites (do not create new implementation issues yet):**

1. One shared host-step contract and runtime handler policy (X1). Record the
   owner in the amendments; assign to #1148 first or a separately approved
   prerequisite before #1164 starts.
2. One dynamic reporting provider/catalog contract and pinned provider
   descriptor (X2/DB8). Assign to reporting work owned by #1165, with
   publication/catalog/preview/store updates explicit.
3. One lifecycle/purge/reset/backup contract across Reporting, Operations,
   Projects/runs, Email and Databases (X3, R5, R1, D4, E12, DB10).
4. Database SQLite authorizer/parser and pinning/operator-policy decisions
   (DB1–DB4) before #1160/#1161.
5. Mail/MIME dependency and sender-authentication/loop decisions
   (E1/E7/E14) before #1156/#1159.
6. Issue-body scope corrections for #1146–#1149, #1152, #1153, #1157–#1159,
   #1160, #1164 and #1165 after record approval. These are scope amendments,
   not new implementation issues.

No new implementation issue was created in this review.

## 9. Decisions requiring explicit approval

These are architectural or product decisions, not implementation details.
Approve, modify or reject each before amending a record.

| # | Decision | Recommendation | Consequence if deferred or rejected |
| --- | --- | --- | --- |
| A1 | Shared host-step seam and runtime handler policy (X1) | One Conductor/Core host-step contract injected once; fail-closed Python handler for host-only steps; assign to #1148 first and have #1164 reuse it. | Two incompatible seams and duplicated `WorkflowRunService` changes; runtime contract tests break. |
| A2 | Report human authority and mixed-action semantics (R1/R2/R3) | Keep human-only authority; require active human initiator with no executing service/agent; either make `report.generate` exclusive or document whole-run denial; add handover visibility and one refusal contract. | Service-delegated runs may bypass human-only boundary; mixed rules stop unrelated actions or have contradictory error behavior. |
| A3 | Reporting cancellation policy (R4) | Choose authority-only cancellation or new trigger-aware permission for any active human with `reporting.generate`; define behavior after authority loss. | Implementation cannot satisfy both the new policy and existing `CancelGeneration` checks. |
| A4 | Reporting cleanup scope and lifecycle/purge (R5/X3/R1) | Host-operator-only global maintenance or true organization-scoped cleanup; add Reporting purge and complete Operations purge; define reset-owner/backup behavior. | Cross-tenant snapshot deletion risk; report rows survive organization removal or owner reset; current claims are false. |
| A5 | Reporting audit contract and rejected-trigger durability (R6) | Safe token format, explicit new event metadata, dedicated/nullable rejected-trigger audit path; reconcile terminal outbox before failure (R7). | Trigger acceptance or rejection cannot be audited reliably; accepted job can be duplicated after exhausted retries. |
| A6 | Report schedule occurrence model and duplicate calendar source (D1) | Define current-slot/next-slot/catch-up/running rules; exclude report-action rules from generic `automation_trigger` and require both permissions for `report_schedule`. | Wrong occurrences, duplicate entries, report-rule name leak under weaker permission. |
| A7 | Dated owner read contracts and project idempotency (D2/D3) | Name bounded owner read interfaces; add durable subresource idempotency or change to ETag-only. | Providers scan or return wrong scope; write retries duplicate or claims about idempotency are false. |
| A8 | Dated backup/restore and approval-round/deliverable semantics (D4/D5/D6) | Explicit schema on restore, overwrite delete list; one approval round row per pending interval; decide targets before first run and exact produced rule. | Stale restored rows, missing constraints, wrong approval deadlines and deliverable status. |
| A9 | Calendar API/UI default and permission contract (D8) | OpenAPI/generated schema updates; decide default-on vs opt-in; require both permissions for report schedule filter; URL-encode links. | Breaking OpenAPI/client drift and inconsistent overlay visibility. |
| A10 | Email loop prevention, handoff crash and post-handoff audit (E1/E2/E3) | Host sent marker + sent-id suppression; persisted handoff phase; lease-expired post-handoff becomes `unknown`; never reset accepted send on audit failure. | Infinite workflow loops, duplicate real email, or audit failure causing duplicate delivery. |
| A11 | Email approval expiry, project scope and RBAC/offboarding (E4/E5/E6) | New draft version after expiry; `project_id NOT NULL` in first slice or explicit org grant; exact role matrix; decide self-approval and recheck approver at dispatch. | Schema/consistency violation; null-project sends unapprovable; unauthorized or stale approval path. |
| A12 | Email inbound trust boundary, binding identity and content retention (E7/E8/E9/E10) | Allowlist is routing not auth; provider authentication/trusted relay or explicit accepted risk; one binding per mailbox or per-binding ingestion; mapped input field and retention; safe fetch contract. | Forged sender starts workflows; cursor collisions; missing trigger payload; oversized attachments downloaded. |
| A13 | Email first-slice plaintext vs HTML and mail library/licence (E11/E14) | Plain text only now; reject HTML until approved sanitizer; choose/review mail/MIME library before #1156. | Active content/MIME risks or unplanned dependency/estimate; provider scope ambiguity. |
| A14 | Database SQLite enforcement and parser policy (DB1/DB2) | SQLite authorizer/strong relation allowlist plus named parser/bounded grammar, function/side-effect policy and fail-closed unresolved handling. | SQL allowlist unenforceable; parser/security guarantees and estimates open-ended. |
| A15 | Database network and tenant policy (DB3/DB4) | Pin address or IP-literal, fail closed otherwise; database-specific mapped-address classifier; operator-owned roots/private ranges. | Credential sent to rebinding destination; tenant manager can reach private network or another tenant's SQLite file. |
| A16 | Database version pinning and workflow data policy (DB5/DB6/DB7) | Pin connection/project/version/hash; shared host-step seam and principal precedence; public/internal only for workflows or explicit confidential grant/output policy. | Published query retargeted; owner/automation confusion; confidential rows exposed in run outputs. |
| A17 | Dynamic reporting catalog and provider permissions (X2/DB8) | Organization/project/principal-aware catalog and provider resolver; pinned provider descriptor; exact permission matrix preserving existing reporting checks; type mapping. | #1165 cannot validate or publish dynamic providers; permission regression or type mismatch. |
| A18 | #1160/#1161 boundary and lifecycle consistency (DB9/DB10/X3) | #1160 owns contracts/routes with fail-closed unavailable, #1161 owns SQLite execution; add reset-owner/old-archive/restore-disabled rules. | #1160 cannot complete verify/schema; data/credentials survive reset or auto-enable after restore. |
| A19 | Cross-module lifecycle contract and SaaS scope (X3/X5/E12) | Define per-store purge/reset/backup and old-archive rules; document single-host/SaaS limits; do not claim shared state before it exists. | Inconsistent retention/credentials and misleading SaaS assumptions. |

### 9.1 Alternatives and trade-offs for approval decisions

| Decision | Available alternatives | Trade-offs | Recommendation |
| --- | --- | --- | --- |
| A1 Shared host-step seam (X1) | One shared interface; one interface per module; extend runtime only. | Shared seam adds one Conductor/Core contract and handler registry but avoids two `WorkflowRunService` integrations. Runtime-only would put host DB/report capabilities in Python, which violates the boundary. | One shared seam with fail-closed Python handler. |
| A2 Report authority/mixed actions (R1–R3) | Keep human-only authority; allow service fallback; isolate report action in mixed rules; reject mixing. | Service fallback weakens the approved human-only reporting rule. Isolating actions complicates atomic rule batches. Rejecting mixing in the first slice is simplest and avoids surprising whole-run denial. | Keep human-only authority; reject mixing in first slice or document whole-run denial. |
| A3 Cancellation policy (R4) | Existing initiator-only; authority-only; any active human with `reporting.generate`; disable cancellation for triggers. | Initiator-only blocks handover/admin cleanup; any-human broadens who can stop another user's job; disabling leaves stuck jobs. | Choose authority-only if tight; otherwise any active human with reporting permission on scope and test it. |
| A4 Cleanup/lifecycle (R5/X3) | Host-operator global cleanup; organization-scoped cleanup; keep manual-only. | Manual-only avoids code but leaves stale snapshot bytes; global API through tenant route violates isolation; org-scoped cleanup needs a store query and per-org cadence. | Host-operator global maintenance or true org-scoped cleanup; add Reporting purge. |
| A5 Audit/reconciliation (R6/R7) | Safe token format; dedicated rejected-trigger audit; nullable generation id; no reconcile before terminal failure. | Changing existing outbox schema/audit contract touches tests; no reconciliation risks duplicate accepted jobs. | Change contract once and reconcile before terminal failure. |
| A6 Schedule occurrence model (D1) | Project `claimed_scheduled_for` only; `next_due_at` only; both with explicit state; drop report schedule overlay. | `next_due_at` alone misses due/running current slot; `claimed_scheduled_for` alone omits next future slot; dropping overlay loses planned calendar value. | Both with explicit rules; exclude report rules from generic `automation_trigger`. |
| A7 Owner reads/idempotency (D2/D3) | New owner read ports; reuse Operations base; ETag-only writes; durable subresource idempotency. | Reusing Operations base returns empty for project filters; ETag-only weakens retry contract; durable idempotency adds store/retention work. | Named bounded owner reads; decide durable idempotency vs amend contract to ETag-only. |
| A8 Backup/approval/deliverable (D4–D6) | Rely on archive CAS; explicit schema restore; one approval row per decision or per pending interval; targets before first run. | Archive CAS loses constraints; explicit schema requires migration maintenance. Per-decision rows blur intervals; per-interval rows need synthetic-row mapping. Targets before first run need expanded UI. | Explicit schema/overwrite lists; one row per pending interval; decide target eligibility explicitly. |
| A9 Calendar API/defaults (D8) | Default-on new overlays; opt-in; expand existing automation source instead of new source. | Default-on changes existing responses/tests; opt-in needs UI design. Expanding old source mixes permission and action semantics. | New source with opt-in/default decision explicit and both permissions required. |
| A10 Email loop/crash/audit (E1–E3) | Allowlist-only; host marker only; sent-id suppression only; marker plus sent-id; webhook-style reset on audit failure. | Allowlist-only loops on self-mail; marker alone can be stripped by forwarding; sent-id alone may miss provider variants. Webhook reset duplicates accepted mail. | Host marker plus sent-id suppression; handoff checkpoint; preserve accepted send after audit failure. |
| A11 Email approval/scope/RBAC (E4–E6) | One decision per version with new version on expiry; attempt-scoped approvals; nullable org drafts; project-only drafts. | Attempt-scoped approvals loosen immutability; org drafts need new org-grant model; project-only is simpler but blocks org-wide drafts. | New draft version after expiry; `project_id NOT NULL` in first slice unless org grant is designed. |
| A12 Email inbound trust/schema (E7–E10) | Allowlist as auth; provider authentication evidence; trusted relay; quarantine/approval. | Provider evidence is not uniform across local IMAP/Gmail/Graph; quarantine delays automation; allowlist alone is spoofable. Multiple bindings need shared ingestion or one-binding constraint. | Treat allowlist as routing; require provider evidence/trusted relay or explicit accepted risk; one binding per mailbox in first slice. |
| A13 Email HTML/library (E11/E14) | Plain text only; reject HTML; add sanitizer now; use existing/custom mail stack. | Plain text reduces capability but removes sanitizer risk; sanitizer adds dependency/tests; custom mail stack increases security/estimate risk. | Plain text first; choose reviewed mail/MIME library before #1156. |
| A14 SQLite/SQL parser (DB1/DB2) | SQLite authorizer; parser-only; database roles (not available); external engine only. | Parser-only cannot prove relation access; authorizer gives real allowlist but needs authorizer callback and view policy; parser/function policy is still needed for dialect safety. | Authorizer plus named parser/function policy; fail closed. |
| A15 Network/tenant policy (DB3/DB4) | Pin address; IP-literal only; allow residual rebinding; org-managed private networks vs operator-managed. | Residual rebinding risks credential/data exposure; IP-literal limits hostname use; operator policy adds deployment work but protects tenants. | Pin or IP-literal; operator-owned roots/private ranges. |
| A16 Query pinning/workflow data (DB5–DB7) | Pin connection/project on version; freeze query parent; public/internal only workflows; confidential grant. | Freezing parent simplifies schema but reduces editability; grants add policy complexity; public/internal-only is safest. | Pin version values; shared host-step seam; public/internal-only first slice unless explicit grant model is approved. |
| A17 Reporting catalog/permissions (X2/DB8) | Static catalog + extension list; dynamic resolver; separate database report module. | Extension list cannot publish/preview dynamic providers; dynamic resolver changes reporting internals; separate module duplicates reporting engine. | Dynamic catalog/provider contract preserving existing reporting permissions. |
| A18 #1160/#1161/lifecycle (DB9/DB10) | Split contract vs execution; let #1160 execute SQLite; defer verify routes. | Letting #1160 execute exposes it to adapter scope; deferring verify leaves acceptance gap; splitting needs explicit unavailable states/tests. | #1160 contracts/routes with fail-closed unavailable, #1161 SQLite execution; add reset/restore rules. |
| A19 Lifecycle/SaaS scope (X3/X5) | Per-module ad hoc purge; shared lifecycle contract; claim SaaS readiness now vs document single-host. | Ad hoc purge already leaves gaps; shared contract needs cross-module tests; premature SaaS claim misleads operators. | Shared lifecycle contract; document single-host limits now. |

### 9.2 Implementation details that do not need a separate approval

After the above decisions, these can be settled by implementation tests and
normal review: exact DTO/field names, migration numbering and test-fixture
updates, URL escaping details, exact SQLite DDL trigger spelling, parameter
limit handling inside the approved 16/20/50 caps, provider fake-server
layout, UI copy, and issue-body wording that applies approved decisions.
Changing an approved cap, permission boundary, retention window, schema
ownership or workflow semantics is not an implementation detail.

## 10. Prioritized risks and recommended next steps

### 10.1 Priority risks

| Priority | Risk | Impact | Mitigation / decision |
| --- | --- | --- | --- |
| P0 | Email self-send loop, post-handoff retry, post-handoff audit rollback | Infinite loops or duplicate real email with no recall; provider/account damage | Approve E1/E2/E3 amendments before #1155/#1156; add crash/loop/audit tests. |
| P0 | SQLite allowlist assumption and DNS rebinding allowance | Cross-relation read or credential exposure to unintended host; invalidates read-only security claim | Approve DB1/DB3; require authorizer/pinning or fail-closed; do not start #1160/#1161. |
| P0 | Reporting cleanup global vs tenant route; lifecycle gaps | Cross-tenant snapshot deletion; report/Operations rows survive organization removal; audit incompatibility | Approve R5/X3/R1/R6; add purge/cleanup/audit contract and tests. |
| P0 | Reporting human-only workflow attribution and rule mixing | Service/agent run bypasses human boundary; unrelated actions denied | Approve R2/R3; add service/agent/mixed-rule tests. |
| P1 | Calendar report schedule duplication/permission leak and occurrence math | Duplicate entries, wrong slots, report-rule title leak | Approve D1; update report/dated docs and generic provider; tests. |
| P1 | Missing shared host-step seam and dynamic reporting catalog | Two incompatible implementations; #1164/#1165 blocked or rework | Approve X1/X2; assign owners before #1148/#1164/#1165. |
| P1 | Dated backup restore constraints/deliverable/approval-round gaps | Data loss, stale rows, unactionable target or deadline metadata | Approve D4/D5/D6; add backup/round tests. |
| P1 | Email approval/RBAC/project/inbound schema contradictions | Cannot implement approval expiry, grants, retry or cursor semantics consistently | Approve A11/A12; update schema/API/issue scope. |
| P1 | Database reporting integration/permissions/workflow data exposure | Saved-query providers cannot publish/preview; confidential data leaks into run outputs | Approve A16/A17; update reporting provider/catalog and output policy. |
| P2 | Email mail/MIME library and provider external prerequisites | Estimate/dependency surprise; Gmail/Graph scope mismatch | Approve A13/A18; choose library and fix #1157/#1158/#1159 issue wording before live work. |
| P2 | Single-host/SaaS assumptions and old archive behavior | Future migration cost and misleading deployment expectations | Clarify X5/X3; add operator limitations and old-archive tests. |

### 10.2 Recommended next steps

1. Decide A1–A19 in §9. Do not approve or unblock child issues until the
   affected records are amended.
2. Apply approved amendments to the four design records in one focused
   documentation change per record or one coordinated documentation PR. Keep
   the records **proposed** until maintainer approval; no child issue is
   unblocked by this review.
3. Correct child issue bodies and dependency text after record approval, using
   §8: #1146–#1149, #1152, #1153, #1157–#1159, #1160, #1164 and #1165 are the
   main mismatches. Do not create new implementation issues yet.
4. Before #1160/#1161, settle and review the SQLite enforcement mechanism and
   SQL parser/function policy; if that work exceeds the issue estimate, split
   it through normal approval rather than silently expanding scope.
5. Before #1156/#1159, choose the mail/MIME dependency and sender
   authentication/loop boundary; record external provider acceptance items
   separately.
6. Re-run the cross-design review after amendments, with an independent
   reviewer checking the updated diff and repository evidence. Only then
   request approval to unblock implementation.

### 10.3 Verification performed and limitations

- Verified the merged records and referenced implementation paths on
  `origin/main` at `6a7293e`, including store migrations, host services, RBAC
  and route policies, backup/lifecycle code, calendar providers, workflow
  execution, reporting providers/catalog, audit contracts, vault patterns and
  repository tests.
- Inspected all 20 open child issue bodies #1146–#1165 through the GitHub API.
- This was a documentation review. No application code, schema, migration or
  design record was changed; no tests were run as an implementation check. The
  repository checks run for this PR are recorded in the PR and final report.
- No live SMTP/IMAP, Gmail, Microsoft Graph, PostgreSQL or SQL Server endpoint
  was contacted. External provider/licence acceptance remains operator
  evidence, not a claim of this review.
