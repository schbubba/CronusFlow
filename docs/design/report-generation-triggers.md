# Scheduled and triggered report generation

Status: **approved design record for issue #1130**, amended after the
maintainer decision review (decisions A1–A6 and A19, 2026-12-27). Written
against `main` at `3d064d8` on 2026-12-27. This is design-only: it adds no
runtime code, database migration, API route, UI or dependency. Child issues
#1146–#1149 and dependent issue #1152 stay blocked until the amended records
have been reviewed, the dependency relationships have been updated, and the
maintainer explicitly approves implementation.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the approved choice recorded in this design.

Related documents: [document and reporting services](document-reporting-services.md),
[document reporting Phase 0 decisions](archive/document-reporting-phase0-decisions.md),
[business operations layer](business-operations-layer.md),
[business operations Phase 0 decisions](archive/business-operations-phase0-decisions.md),
[declarative workflows](declarative-workflows.md),
[platform webhooks](platform-webhooks.md),
[organization and RBAC](organization-rbac.md),
[security audit](security-audit.md), [target architecture](architecture.md),
[platform calendar](platform-calendar.md), [operator guide](../operator-guide.md),
[administrator guide](../admin-guide.md),
[full-instance backup](../reports/full-instance-backup.md),
[reporting POC evidence](../reports/archive/reporting-poc-evidence.md),
[backlog index](../backlog/README.md), and
[documentation index](../README.md).

## 1. Summary and scope boundary

**Goal:** let report definitions run on a schedule, from an Operations rule,
or from a workflow step without adding a second scheduler, renderer, snapshot
store, artifact store or report worker.

The existing reporting worker already owns durable jobs, bounded retries,
leases, canonical snapshots, source references, rendering, artifact output and
lineage. This design adds **trigger producers** that submit the same durable
generation job through one host service.

**Decision:** the platform reuses two existing trigger producers:

1. **Operations time and event triggers** for scheduled reports and for reports
   triggered by Operations business events. A new closed rule action
   `report.generate` submits a report request through a durable Operations
   outbox. A scheduled report is an enabled Operations rule with a time trigger
   and a `report.generate` action. There is no report-specific timer loop.
2. **A host-mediated workflow step** `report.generate@1.0.0` for a report
   requested as a side effect of a workflow run. The host intercepts the step in
   the workflow run path, checks authority and creates the same durable
   generation job. The step does not render, poll or call the Python step
   runtime.

Manual preview, generate, refresh, regenerate and download paths remain as they
are. All trigger-created jobs use the existing reporting job states, worker,
lease recovery, snapshot capture, source references, artifact ownership,
download routes and audit outbox.

**Human-only boundary:** report definitions, templates, branding and manual
generation remain human-only under `reporting.manage` and `reporting.generate`.
Report generation never executes under a service identity or agent identity.
Workflow-triggered reports require an appropriately authorized human
principal (the active human run initiator). Scheduled and Operations-triggered
reports use the explicitly stored human authority from the published rule
version; a human does not need to be interactively present when the scheduled
job executes. The host re-checks that human authority and its current
permissions at dispatch and at rendering. In the first implementation a rule
that contains `report.generate` must contain exactly one action and that action
must be `report.generate`; mixed-action or multi-action rules are rejected at
validation rather than partly executed or isolated.

**Primary constraint:** no paid service, external account, external delivery
or network call is needed. Local delivery means the generated document is
available through the existing authenticated Reporting download route. Email,
webhook, chat, signed outbound links and other external delivery are deferred.

**Non-goals for this design:**

- A new reporting scheduler, timer loop, queue worker or renderer.
- Schedule metadata inside workflow packages.
- Floating "latest" report or template versions in triggers.
- External delivery, notifications through a new channel, or publish-to-web.
- Running report generation as a service identity or agent.
- Mixed-action Operations rules that combine `report.generate` with another
  action kind.
- Letting report parameters or workflow packages contain SQL, templates,
  expressions, prompts, URLs or secrets.
- Automatic age-based deletion of generated documents.
- Calendar overlay implementation in this record (child #1152 uses this record
  and #1147).

## 2. Existing evidence

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Reporting store | `dotnet/src/StoryForge.Reporting.Data/ReportingDbContext.cs` owns `reporting.db` through the current EF Core model (schema version `1` in `storyforge_schema`) for definitions, template versions, generation jobs, snapshots, source references, branding, project template overrides, generation requests and the generation audit outbox. | Model-based schema initialization validates trigger provenance and idempotency objects. Keep jobs, requests, snapshots, source references and artifact ownership unchanged. |
| Generation jobs and worker | `ReportingGenerationService.RequestGeneration`, `RefreshGeneration` and `RegenerateGeneration` create durable jobs with an `Idempotency-Key`, canonical request fingerprint, pinned report/template/format, frozen initiator identity, parameters, `asOf`, time zone and locale. `ReportingGenerationService.RunWorkerOnce` claims jobs with leases, recovers expired leases, reuses snapshots and retries bounded failures. | Trigger submissions call one shared trigger entry point that creates the same job and request record. The worker remains the only renderer executor. |
| Job policies and states | `ReportingStore.Records.cs` defines `ReportingGenerationJobStates` (`queued`, `running`, `completed`, `failed`, `cancelled`) and `ReportingJobPolicies` (`DefaultMaxAttempts = 3`, `MaxAttempts = 5`, `DefaultLeaseSeconds = 120`, `MaxRetryDelaySeconds = 3600`). `ReportingStore.Jobs.cs` owns `CreateGenerationJob`, `ClaimGenerationJob` and `RecoverExpiredGenerationJobs`; `ReportingStore.JobTransitions.cs` owns completion, failure, cancellation request and cancellation acknowledgement. | Reuse all states, retry bounds, lease fencing and cancellation acknowledgement. Do not add a second job table or state machine. |
| Request idempotency | `report_generation_jobs` has `UNIQUE (organization_id, idempotency_key)` and stores `request_fingerprint`; `CreateGenerationJob` returns an existing job when the key and fingerprint match and throws `report.idempotency.conflict` when the fingerprint differs. `ReportGenerationRequestValidator.Fingerprint` hashes canonical request fields with SHA-256. | Trigger request keys become the job idempotency keys. The same key and fingerprint reuse the job; a different fingerprint is a visible conflict. |
| Worker authority re-check | `ReportingGenerationService.Mapping.cs` rebuilds `FrozenPrincipal` from the stored request and `HasWorkerAuthority` re-checks active status and `reporting.generate`, `reporting.read`, `project.read` or `operations.read` before snapshot capture and render. | Trigger requests store a real human reporting authority as the initiator. Existing worker authority re-check then covers trigger jobs without weakening permissions. The host also refuses workflow runs that have `ExecutingServiceIdentityId` or `ExecutingAgentId`, and requires an active human `InitiatedByUserId`; scheduled/Operations triggers do not require an interactive human at execution. |
| Snapshots and lineage | `ReportingGenerationService.Snapshots.cs` captures a canonical bounded snapshot, rejects restricted fields, writes `report_snapshots` and `report_source_references`; `ReportingGenerationService.Worker.cs` writes project artifacts or organization documents, records artifact edges and reconciles pending artifacts. `ReportingStore.Snapshots.cs` expires snapshots 30 days after terminal state and `CleanupExpiredSnapshots` clears only snapshot bytes. | Trigger jobs use the same snapshot, source references, output artifact/document and lineage path. Trigger provenance stores only identifiers and safe metadata, never parameters, rows or document bytes. |
| Reporting worker host loop | `dotnet/src/StoryForge.App/Web/WebCommand.cs` starts `RunReportingGenerationLoopAsync` with a 250 ms period, calls `RunWorkerOnce("host-reporting-worker", ...)` and records host loop failures. | Reuse this loop for bounded host-operator-only automatic snapshot cleanup timing and unchanged job processing. Do not add another host timer loop. |
| Manual snapshot cleanup | `dotnet/src/StoryForge.App/ReportingCommand.cs` implements `StoryForge.App reporting cleanup-snapshots --data <dir> [--json]`; before this amendment, `docs/operator-guide.md` and `docs/admin-guide.md` described cleanup as manual and not scheduled. | Keep the CLI as a host-operator-only global cleanup path and add bounded automatic cleanup in the host reporting loop. Do not expose a global cleanup route or purge to ordinary organization administrators. Operator, admin and install documentation now state the host-operator automatic cleanup and the available CLI. |
| Reporting API and permissions | `ReportingGenerationEndpoints.cs` exposes organization/project preview, generate, refresh, regenerate, cancel, list, detail and download routes. `RbacAuthorization.Reporting.cs` marks preview/generate/refresh/regenerate/cancel `reporting.generate` with `humanOnly: true`; read routes use `reporting.read`. `RbacCatalog.cs` grants `reporting.generate` to Owner, Administrator, Manager and Contributor, but `docs/design/organization-rbac.md` says service identities and agents cannot exercise it. The current `CancelGeneration` service check is initiator-only. | Keep definition/template/branding management human-only. Add trigger read routes with `reporting.read`; trigger configuration remains in its owning human-only surface. Change cancellation to allow any active human with `reporting.generate` on the relevant organization/project/report scope, with audit actor and reason. Add no tenant cleanup route; global cleanup is host-operator-only through the CLI and host loop. |
| Reporting audit | `ReportingAuditEvents.cs` defines a closed event list (`report.generation.requested`, `report.generated`, `report.generation.failed`, `report.generation.cancelled`, document read/download); `ReportingAuditContract.cs` validates allowed metadata keys and rejects free text; `SafeToken` accepts `^[A-Za-z0-9][A-Za-z0-9_.:+-]*$` and rejects `@`; the worker writes audit through `report_generation_audit_outbox` and `DrainGenerationAuditOutbox`; that table has `generation_id TEXT NOT NULL`. | Extend the closed reporting audit list and safe metadata for trigger provenance, cancellation actor/reason and cleanup; use safe source-version tokens without `@`. Insert trigger-request audit in the same reporting transaction as the job. Add a dedicated rejected-trigger audit outbox because a rejected trigger has no generation id; do not weaken the existing outbox constraint. |
| Operations triggers and rules | `StoryForge.Operations/Rules.cs` defines the closed `phase3-v1` catalogue with event/time triggers, conditions and action kinds. `RuleTimeSchedules.cs` handles fixed, interval, weekly local-time with explicit IANA zone and relative time references. `OperationsStore.TimeTriggers*.cs` owns durable due rows, catch-up policies (`latest`, `skip`, `all`), retry, leases and `trigger_fires`. `OperationsTimerLoop.cs` wakes `OperationsRuleRunner.ProcessTimeTriggersOnceAsync`; the host starts the loop once. | Scheduled reports reuse Operations time triggers and schedule math. Event-triggered reports reuse Operations event rules and rule runs. No report schedule table or report timer loop is added. |
| Operations execution and outbox | `OperationsRuleRunner.cs` claims rule runs with leases, validates the designated automation identity, pre-checks action permissions, applies the action batch atomically and writes rule run actions. `OperationsStore.RuleActions.Workflows.cs` writes `operations_outbox` with request key `rule:<ruleRunId>:<actionIndex>` inside the action transaction. `OperationsOutboxDispatcher.cs` leases and dispatches with bounded retries and failure audit/business events. | Copy the durable-outbox shape for the new `report.generate` action. The rule action transaction writes a report outbox row with a deterministic key; the dispatcher calls the reporting trigger boundary. |
| Operations failure visibility | `OperationsRuleRunner.FailRun` sets a failed rule/trigger state and creates an exception work item; `OperationsStore.TimeTriggers.Completion.cs` schedules bounded retry; `OperationsOutboxDispatcher` records outbox failures. | Failed report dispatch and failed report generation must remain visible without pretending the render succeeded. The report outbox adds a terminal failure path that creates an Operations exception work item and safe audit event. |
| Workflow step boundary | `WorkflowStepTypes.Platform` in `dotnet/src/StoryForge.Core/Workflows/WorkflowStepTypes.cs` defines supported step types; `WorkflowStepTypeCatalog` validates definitions. `WorkflowRunService.cs` hard-codes `human.approval` in the host before the runtime call, enforces timeouts and writes `run_steps`/`run_events`; there is no shared host-step seam yet. `WorkflowRunRecord` records `InitiatedByUserId`, `ExecutingServiceIdentityId` and `ExecutingAgentId`. `IHostRunStarter.cs` is the existing host boundary for starting runs from other modules. `src/inference/workflow/handlers.py` keeps a contract-completeness stub for host-owned approval, and the runtime handler test checks an exact handler set. | Add one shared host-step contract in Conductor/Core, injected once into `WorkflowRunService`, and implement `report.generate@1.0.0` as its first user; #1164 reuses the same seam. The host refuses runs with an executing service or agent identity and requires an active human initiator. Python never renders a report, never reads `reporting.db` and never receives a reporting credential; its handler is fail-closed unless intercepted by the host, and the exact handler-set test is updated with the shared contract. |
| Reporting UI | `ui/src/pages/ReportingPage.tsx` shows Definitions, Templates, Branding and Generation history; `ui/src/components/reporting/ReportGenerationHistory.tsx` lists generation jobs and details; `ProjectReportsPanel.tsx` embeds project reporting. | Extend the generation history and add trigger/local-delivery views in #1149. No tenant cleanup view is added; no new top-level navigation destination is required. |
| Backup and restore | `dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService.cs` includes `reporting.db` in the encrypted full-instance backup set. Reporting snapshots and artifact metadata are included per `docs/design/archive/document-reporting-phase0-decisions.md`. | Trigger provenance lives in `reporting.db` and the report outbox lives in `operations.db`; both are covered by full-instance backup and restore. Restore keeps trigger keys and generation ids stable so retries remain idempotent. |
| Calendar schedule gap | `docs/design/platform-calendar.md` records that reporting has no schedule or due date and that scheduled report occurrences are a read-only overlay gap. `OperationsStore.TimeTriggers` advances `next_due_at` and keeps the current slot in `claimed_scheduled_for`; `CalendarAutomationTriggerEntryProvider` projects all Operations time triggers with only `operations.rules.read`. | #1152/#1153 read report schedule occurrences from the Operations trigger read model added by #1147, using the current slot (`claimed_scheduled_for`) and next due (`next_due_at`). Exclude report-action rules from the generic `automation_trigger` provider; require both `operations.rules.read` and `reporting.read` for `report_schedule`; new overlays are opt-in. Do not create a second schedule store. |

## 3. Boundary decision

### 3.1 Options compared

| Option | Result |
| --- | --- |
| Add a report scheduler in Reporting with its own cron, time-zone, catch-up, lease and retry tables. | Rejected. It duplicates Operations time triggers (`triggers`, `trigger_fires`, `OperationsTimerLoop`, `RuleTimeSchedules`), creates two scheduling authorities and violates the "avoid two schedulers" constraint. |
| Let workflow packages declare schedules, triggers or report generation targets. | Rejected. Packages stay declarative and portable; no schedule, credential, reporting database access or host callback belongs in a package. Workflow runs already start from Operations rules or the host run boundary. |
| Use Operations time/event triggers for schedules and event rules, add one host-mediated workflow step for run-time side effects, and submit both to the existing reporting job worker. | **Chosen.** One schedule authority, one job worker, one renderer/snapshot/lineage path. |
| Run report rendering inline inside a rule action or workflow step. | Rejected. Renderers can take up to the existing 60-second timeout and fail/retry; inline rendering would block rule/workflow leases, duplicate retry logic and bypass reporting snapshots/audit. |

### 3.2 Decision: trigger producers around the existing reporting worker

**Decision:** trigger producers submit jobs; the reporting worker remains the
only component that captures snapshots and renders documents.

- **Operations** owns schedule definitions, event filters, trigger runtime
  state, rule versions, rule runs, rule action validation and the report outbox.
  It does not read or write `reporting.db` directly.
- **Reporting** owns the reporting store, trigger provenance, idempotency and
  fingerprint contracts, the generation job/request, snapshots, renderers,
  local outputs, lineage, trigger status reads and cleanup. It exposes narrow
  store/contracts and does not implement cross-module orchestration.
- **Workflow** owns run state, steps, events, approvals and a shared host-step
  contract in Conductor/Core. `WorkflowRunService` receives that contract
  through dependency injection; the workflow module does not reference
  Reporting internals.
- **Host** (`StoryForge.App`) wires the interfaces together. `ReportTriggerService`
  is a host service (in `StoryForge.App/Web/Reporting`, over narrow Reporting
  contracts), matching the existing host-layer pattern. The host also owns the
  Operations rule validation adapter, the report outbox dispatcher and the
  host-step handlers, including `report.generate@1.0.0`.

The dependency direction stays:

```text
StoryForge.Operations  ──(Operations DB, rule action, report outbox)──┐
StoryForge.Conductor   ──(run step, run events, host step callback)────┼─> StoryForge.App host
StoryForge.Reporting   ──(reporting DB, trigger service, job worker)───┘
```

`StoryForge.Reporting` does not reference Operations, Conductor or App.
`StoryForge.Operations` does not reference Reporting. `StoryForge.Conductor`
does not reference Reporting. Cross-module calls use the existing host-layer
pattern (`ReportingGenerationService` already composes Reporting, Conductor and
App types in `StoryForge.App/Web/Reporting`).

**No second timer or render worker:** the only schedule wake-up is
`OperationsTimerLoop`; the only outbox wake-up reuses
`OperationsOutboxDispatcher`'s host loop; the only report execution loop is
`RunReportingGenerationLoopAsync`.

## 4. Architecture and storage

### 4.1 End-to-end flows

**Scheduled or event-triggered report:**

1. A human with `operations.rules.manage` creates or versions an Operations
   rule. When the rule contains `report.generate`, the host validates the
   report reference, scope, parameter map and the human's reporting authority
   at publish time and stores the pinned reporting authority on that immutable
   rule version. A rule that mixes `report.generate` with any other action
   kind, or adds any second action, is rejected at validation; it is never
   partly executed.
2. The existing Operations timer/event path claims a trigger or event rule and
   creates a rule run with a deterministic `trigger_or_event_key`:
   `trigger:<triggerId>:<scheduledFor>` for time triggers or the business event
   key for event triggers.
3. The rule runner executes the action batch in one `operations.db`
   transaction. For `report.generate`, it writes one
   `operations_report_outbox` row with request key
   `rule:<ruleRunId>:<actionIndex>` and returns the outbox id as the action
   target.
4. The existing outbox loop claims the row with a lease and calls the host
   reporting trigger service. The request carries the frozen rule version,
   pinned report reference, resolved report parameters, trigger instant, and
   human reporting authority.
5. `ReportTriggerService` validates current state and the stored human
   authority at dispatch, then creates the reporting job, generation request
   and `report_generation_triggers` row in one `reporting.db` transaction. An
   active human does not need to be interactively present at dispatch; the
   stored authority must still be active and permitted for the report scope.
   If the same trigger key already exists with the same fingerprint, it returns
   the existing job; a different fingerprint returns
   `report.idempotency.conflict`.
6. The outbox row is marked dispatched with the returned `generationId`. On a
   transient failure it stays retryable. Before a terminal refusal becomes
   `failed`, the dispatcher reconciles with Reporting by trigger key: if a job
   exists, the row becomes `dispatched` and clears its parameters; only a
   trigger with no Reporting job becomes terminal `failed`. The dispatcher then
   records a safe audit event and one Operations exception work item without
   emitting a business event that could recursively trigger event rules.
7. The reporting worker claims the job, re-checks the stored human authority
   and its current permissions at render, captures/reuses the snapshot, renders,
   writes the project artifact or organization document, records lineage, and
   writes reporting audit through the existing audit outbox. Trigger and
   generation history show the result and local download availability.

**Workflow-triggered report:**

1. A human starts a workflow run. The run records `InitiatedByUserId` in
   `WorkflowRunRecord`. A run with an executing service identity or agent is not
   a valid reporting authority.
2. The run reaches a `report.generate@1.0.0` step. The shared host-step handler
   intercepts the step before calling `_runtime.ExecuteAsync`, validates the
   pinned report reference, scope, parameters and current human initiator
   authority, requires no `ExecutingServiceIdentityId` or `ExecutingAgentId`,
   and calls the same `ReportTriggerService`.
3. On acceptance, the host records the step result with safe queued-job outputs
   `{generationId, triggerKey, state}` (ids and state only, not artifact or
   document bytes) and continues the workflow. The report job runs later on the
   reporting worker. The step does not render or wait.
4. On refusal or validation failure, the host fails the step with a safe
   diagnostic code and the workflow run follows its normal failure path. No
   report job exists when validation fails before acceptance.

### 4.2 `reporting.db` migration

**Decision:** add migration 5 with the trigger table and
a dedicated rejected-trigger audit outbox. Keep existing tables and
constraints unchanged; in particular, keep `report_generation_audit_outbox`'s
`generation_id NOT NULL`.

```sql
CREATE TABLE report_generation_triggers (
    organization_id TEXT NOT NULL,
    trigger_record_id TEXT NOT NULL,
    trigger_key TEXT NOT NULL,
    trigger_kind TEXT NOT NULL
        CHECK (trigger_kind IN ('operations_rule', 'workflow_step')),
    source_type TEXT NOT NULL
        CHECK (source_type IN ('operations_rule', 'workflow_run')),
    source_id TEXT NOT NULL,
    source_version TEXT NULL,
    source_action_index INTEGER NULL,
    generation_id TEXT NOT NULL,
    project_id TEXT NULL,
    scope_kind TEXT NOT NULL
        CHECK (scope_kind IN ('organization', 'project')),
    report_key TEXT NOT NULL,
    definition_version INTEGER NOT NULL CHECK (definition_version > 0),
    template_key TEXT NOT NULL,
    template_version INTEGER NOT NULL CHECK (template_version > 0),
    format TEXT NOT NULL CHECK (format IN ('xlsx', 'docx', 'pdf')),
    authority_user_id TEXT NOT NULL,
    authority_organization_id TEXT NOT NULL,
    triggered_at TEXT NOT NULL,
    request_fingerprint TEXT NOT NULL,
    created_at TEXT NOT NULL,
    PRIMARY KEY (organization_id, trigger_record_id),
    UNIQUE (organization_id, trigger_key),
    UNIQUE (organization_id, generation_id)
);

CREATE INDEX report_generation_triggers_source
    ON report_generation_triggers (
        organization_id, source_type, source_id, created_at, trigger_record_id);
CREATE INDEX report_generation_triggers_report
    ON report_generation_triggers (
        organization_id, report_key, created_at DESC, trigger_record_id);
CREATE INDEX report_generation_triggers_project
    ON report_generation_triggers (
        organization_id, project_id, created_at DESC, trigger_record_id);
```

**Decisions for this table:**

- `trigger_record_id` is a new opaque id with prefix `rtr_` from
  `ReportingIdentifiers`/the reporting id helper. It is not the source id.
- `trigger_key` is the idempotency key and the reporting job's existing
  `idempotency_key`. The existing unique constraint on
  `(organization_id, idempotency_key)` and the new unique trigger key both
  protect against duplicates.
- `source_version` is the immutable rule version or workflow package version
  as a safe token accepted by `ReportingAuditContract.SafeToken` (letters,
  digits, `_`, `.`, `:`, `+`, `-`; no `@`). Source id is stored separately in
  `source_id`. Rule versions use the numeric version as text; a workflow
  package version that cannot be represented as a safe token must not enter
  audit metadata as free text (the audit uses only the safe version token or
  omits `sourceVersion`). The same safe token rule applies to audit metadata
  `sourceVersion`.
- `source_action_index` is set for Operations rule actions; it is null for
  workflow steps.
- No parameter values, event payloads, raw prompts, SQL, snapshot bytes,
  document bytes, secrets or free-text errors are stored in this table.
  After acceptance, parameters remain only in the existing private
  `report_generation_requests` row and snapshot path. Before acceptance, the
  pending Operations report outbox holds them only until dispatch clears them
  as defined in §4.3 and §6.4.
- The existing `report_generation_requests.request_kind` stays `generate` for
  trigger-created jobs. Trigger provenance is the new table, so no existing
  request-kind check or API field needs a breaking change. The Reporting DTO
  exposes trigger summary separately.
- The existing `report_generation_audit_outbox` stores accepted trigger and
  generation audit events with a real `generation_id`. Migration 5 also creates
  `report_trigger_rejected_audit_outbox` for `report.trigger.rejected` events,
  with the same delivery/retry pattern but no `generation_id` column; this gives
  rejected triggers durable audit storage without weakening the existing
  non-null constraint. Both outboxes are drained by the existing reporting
  audit drain loop.

**Store operations (new file `ReportingStore.Triggers.cs`):**

- `CreateTriggeredGeneration(ReportTriggerRequest, ReportGenerationRequestInput,
  ReportGenerationJobRequest, now)` creates the job, request, trigger row and
  optional audit outbox row in one immediate transaction. It reuses the same
  validation and fingerprint rules as `CreateGenerationJob`.
- `GetTrigger`, `GetTriggerByKey`, `ListTriggers` (organization and project
  scope, bounded limit) and `ListTriggersForGeneration` read safe metadata.
- `CleanupExpiredSnapshots(now)` remains a global, host-operator-only cleanup
  across organizations; it clears expired snapshot bytes only and never
  deletes trigger rows. Add a host-operator-only `PurgeAllData()` reset hook
  for Reporting-owned rows; no organization-scoped purge is added in this
  slice.
- Migration/backup/reset tests cover a trigger row and its generation across
  backup/restore, expired-snapshot cleanup and host-operator reset, including
  the rejected-trigger audit outbox.

### 4.3 `operations.db` migration

**Decision:** add one additive migration in
`OperationsStore.Schema.cs` for `operations_report_outbox` and the reporting
authority column on `rule_versions`. Do not widen the existing
`operations_outbox` table, which is the workflow-run start outbox.

```sql
ALTER TABLE rule_versions
    ADD COLUMN reporting_authority_user_id TEXT NULL;

CREATE TABLE operations_report_outbox (
    organization_id TEXT NOT NULL,
    outbox_id TEXT NOT NULL,
    rule_run_id TEXT NOT NULL,
    rule_id TEXT NOT NULL,
    rule_version INTEGER NOT NULL CHECK (rule_version > 0),
    action_index INTEGER NOT NULL CHECK (action_index >= 0),
    request_key TEXT NOT NULL,
    project_id TEXT NULL,
    report_key TEXT NOT NULL,
    definition_version INTEGER NOT NULL CHECK (definition_version > 0),
    template_key TEXT NOT NULL,
    template_version INTEGER NOT NULL CHECK (template_version > 0),
    format TEXT NOT NULL CHECK (format IN ('xlsx', 'docx', 'pdf')),
    parameters_json TEXT NULL,
    time_zone TEXT NULL,
    locale TEXT NULL,
    triggered_at TEXT NOT NULL,
    authority_user_id TEXT NOT NULL,
    status TEXT NOT NULL CHECK (
        status IN ('pending', 'dispatching', 'dispatched', 'failed')),
    attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    lease_owner TEXT NULL,
    lease_expires_at TEXT NULL,
    next_attempt_at TEXT NOT NULL,
    last_error_code TEXT NULL,
    generation_id TEXT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    dispatched_at TEXT NULL,
    PRIMARY KEY (organization_id, outbox_id),
    UNIQUE (organization_id, request_key),
    CHECK (
        (status IN ('pending', 'dispatching') AND parameters_json IS NOT NULL)
        OR (status IN ('dispatched', 'failed') AND parameters_json IS NULL)
    )
);

CREATE INDEX operations_report_outbox_due
    ON operations_report_outbox (status, next_attempt_at, created_at);
CREATE INDEX operations_report_outbox_rule_run
    ON operations_report_outbox (organization_id, rule_run_id, action_index);
```

**Decisions:**

- The row is written in the same transaction as the rule action batch. If the
  batch rolls back, no report trigger exists. The action returns
  `targetType = "report_outbox"` and `targetId = outbox_id`; the rule run
  action result is visible in Operations history.
- `request_key` is `rule:<ruleRunId>:<actionIndex>`, the same request-key shape
  used by `workflow.run.request` in `OperationsStore.RuleActions.Workflows.cs`.
  The report trigger key equals a namespaced form of this key. Reusing a rule
  run and action index cannot create two outbox rows or two report jobs.
- `parameters_json` is written only while a row is `pending` or `dispatching`.
  The same UPDATE that marks the row `dispatched` or terminal `failed` sets
  `parameters_json = NULL`. It never enters `rule_run_actions.result_json`,
  Operations audit, business events or logs. A crash after Reporting accepts
  the job leaves the pending row and parameters for the idempotent retry; the
  retry returns the existing generation and then clears them. Before any
  terminal `failed` decision the dispatcher reconciles with Reporting by
  trigger key and marks the row `dispatched` if the job exists.
- Extend `OperationsOutboxDispatcher` with a second bounded pass for
  `operations_report_outbox` in its existing host tick. The existing outbox
  loop is the only wake-up; no sibling dispatcher or new timer loop is added.
  The pass claims due rows with leases, calls the host trigger service and
  completes/fails the row.
- Reconciliation happens before terminal failure: if Reporting already has a
  job for the trigger key, the outbox row becomes `dispatched` with that
  `generationId` and clears parameters. Only when no Reporting job exists does
  the row become terminal `failed`. A terminal outbox failure records a safe
  Operations audit event, creates one exception work item through
  `OperationsStore.CreateWorkItem` so failures are visible in the existing
  Operations failures view, and does not emit a business event that could
  recursively trigger event rules (`writeBusinessEvent: false`). It does not
  mark the already-committed rule run actions as succeeded silently. A terminal
  failed outbox row is not retried directly; after the cause is fixed, a new
  rule run or trigger occurrence creates a new row and request key.
- Existing rule-run retries reuse the same rule run identity, request key and
  report trigger key. The reporting store's idempotency check returns the
  existing job if the first dispatch succeeded before a crash.
- `reporting_authority_user_id` is the immutable reporting authority for a
  rule version that contains `report.generate`. The host writes the creator's
  user id when that human creates the version; versions without that action
  write NULL, and existing versions keep NULL. The immutable `rule_versions`
  row keeps the value unchanged. A rule version that contains `report.generate`
  must contain exactly one action, and that action must be `report.generate`;
  mixed-action and multi-action versions are rejected. The store and host
  reject a report action version with a null or
  non-human authority. Scheduled/Operations execution uses this stored human
  authority without requiring an interactive human at execution; dispatch and
  rendering re-check that the user is still active and permitted.

### 4.4 Reporting job and request reuse

Trigger-created jobs use the existing job fields:

- `RequestKind = generate` in `report_generation_requests` (existing valid
  value).
- `IdempotencyKey = trigger_key`.
- `RequestFingerprint` from `ReportGenerationRequestValidator.Fingerprint`,
  including organization, project, report/template pinned versions, format,
  normalized parameters, `asOf`, time zone and locale. The trigger-key prefix
  distinguishes Operations rule and workflow sources, so the existing manual
  fingerprint format stays unchanged.
- `InitiatorType = user`, `InitiatorId = authority_user_id`,
  `InitiatorOrganizationId = authority_organization_id`, and a display name
  obtained from the user directory at dispatch (not trusted from the request).
- `AsOf = triggered_at` in UTC unless the existing request validator already
  requires a fixed value. Triggers do not accept an arbitrary `asOf` override.
- `TimeZone` and `Locale` resolve from the trigger configuration, then the
  existing default (`UTC` and `en-US`) and are validated by the existing
  methods.
- `MaxAttempts` uses the existing reporting default (3), with the existing
  maximum (5). Trigger configuration does not raise reporting limits.

The worker claims and processes this job exactly like a manual job. Trigger
provenance is a read-only join; it does not change renderer selection,
snapshot capture, artifact ownership, artifact graph edges or download audit.

### 4.5 Backup, restore and lifecycle

**Decision:** define a consistent Reporting/Operations lifecycle contract
without forcing other modules to share one implementation. Each store keeps
its own owner and purge code; the contracts below are the responsibilities the
host coordinates.

- **Ownership:** Reporting owns `reporting.db` tables and generated snapshot
  metadata; Operations owns `operations.db` tables and the report outbox. No
  cross-database delete is added. Other module stores keep their own lifecycle
  implementations under the architecture-wide lifecycle requirements in
  `docs/design/architecture.md`.
- **Backup:** full-instance backup includes `reporting.db` and `operations.db`,
  so trigger rows, rejected-trigger audit outbox rows, generation rows and the
  report outbox are covered by the existing encrypted backup. A pending report
  outbox row may contain report parameters until dispatch clears them; backup
  stays encrypted and no unencrypted export contains them.
- **Restore:** restore preserves trigger keys, generation ids, rule run ids,
  outbox request keys and artifact ids. An in-flight report job recovers through
  the reporting lease recovery; an in-flight report outbox row retries through
  its leased dispatch path. Restoring an older archive runs additive migrations
  on open: existing rule versions get a NULL reporting authority and cannot run
  a new `report.generate` action until a human publishes a new authorized
  version; old report data remains compatible.
- **Global cleanup (host-operator only):** `CleanupExpiredSnapshots(now)` is a
  global operation across all organizations. It purges only expired snapshot
  bytes (sets `snapshot_bytes = ''`, `deleted_at`, `expired = 1`) and marks
  `report_generation_jobs.snapshot_expired = 1`. It retains report definitions,
  templates, branding, generation jobs, request rows (including private
  request parameters), source references, trigger provenance, audit history and
  generated documents/artifacts. Cleanup cannot run through an ordinary
  organization-administrator route; the host operator uses the CLI and the
  bounded automatic host loop. Cleanup never bypasses retention and never
  deletes backup archives; after a restore, expired snapshot bytes stay empty
  unless the operator restores an older backup.
- **Host-operator reset:** the existing `--reset-owner` / full-instance reset
  is extended to call a Reporting `PurgeAllData()` hook (all Reporting-owned
  rows and outboxes) and an Operations `PurgeAllData()` hook that includes
  `operations_report_outbox`, `rule_runs` and `rule_run_actions` in addition to
  the existing tables. Reset clears all organizations' Reporting and
  Operations rows; it is not available to ordinary organization
  administrators. The `report_generation_requests` parameters, trigger rows and
  audit outboxes are therefore purged on owner reset while cleanup alone
  retains them. No global Operations cleanup route is exposed to ordinary
  organization administrators.
- **Reporting organization-specific deletion and tenant lifecycle:** explicitly
  deferred to a future capability. This slice does not claim that organization
  removal purges Reporting data, provides tenant-isolated purge, or purges the
  new Operations report rows under organization removal; that future work must
  add isolated organization-scoped purge for every affected Reporting and
  Operations table and generated output and must not reuse the host-operator
  global cleanup path.
- **Migration and old archives:** migration 5 is additive and old reporting
  archives are migrated on open. No destructive downgrade is defined. Backup
  restore of an older archive retains the old generation behavior; new trigger
  rows and outbox tables start empty.
- **Retention:** snapshots expire 30 days after terminal state; generation and
  trigger provenance have no automatic deletion in this slice. Pending
  outbox parameters are cleared at terminal dispatch/failure. Delivered audit
  outbox rows are deleted after submission; failed drains retry.
- **Single-host assumption:** worker processing, automatic cleanup and the
  idempotent lock are per-host assumptions. Multi-instance cleanup or shared
  lease coordination is not claimed until implemented and verified (see
  `docs/design/architecture.md` §4.5 and §11.2).

## 5. Trigger contracts

### 5.1 Pinned report reference and scope

Every report trigger pins all of the following at configuration time:

- `reportKey` and `definitionVersion`
- `templateKey` and `templateVersion`
- `format` (`xlsx`, `docx` or `pdf`)
- scope: `project` with a `projectId`, or `organization` with no project
- normalized report parameters (validated against the pinned definition)
- optional `timeZone` and `locale`

**Decision:** triggers never resolve "latest" versions. The referenced
definition and template versions must both be `published` and compatible at
configuration time and again at dispatch and render time. If either version is
archived, missing, incompatible or its schema cannot be rendered by the
selected format, the trigger fails visibly with the existing safe reporting
code; it does not silently select another version.

The definition scope must match the trigger scope. A project-scoped definition
requires an active project in the trigger organization and the project scope
authority. An organization-scoped definition requires no project and the
organization scope authority. Cross-organization references are not found and
must return safe not-found or refused results without leaking another
organization's identifiers.

Parameters are validated by `ReportGenerationRequestValidator.ValidateParameters`
using the pinned definition. Unknown keys, missing required values, invalid
types, lengths over 500 characters and over 50 parameters are rejected. The
existing default values are applied before fingerprinting. Parameter values
never appear in trigger lists, audit metadata or logs.

### 5.2 Trigger instant and time zone

**Decision:** each trigger has one logical trigger instant in UTC, stored as
`triggered_at` and used as the report's `asOf`:

- A time-triggered Operations rule uses the canonical scheduled slot
  `scheduled_for` (the due instant), not the later dispatch or catch-up time.
- An event-triggered Operations rule uses the business event's `occurred_at`
  (falling back to the rule run's state read time only when the event contract
  has no timestamp).
- A workflow step uses the step attempt start instant.

A retry of the same trigger, outbox row, rule run or workflow step attempt
reuses the stored `triggered_at` and normalized parameters. It does not take a
new wall-clock time, so retries and restores reproduce the same snapshot
window. Time zone resolution uses explicit trigger/action config, then the
Operations trigger's IANA zone where one exists, then `UTC`. The server
operating-system zone is never used. `RuleTimeSchedules` continues to own
weekly local-time conversion and DST behavior.

### 5.3 Operations rule action `report.generate`

**Decision:** add `report.generate` to the closed `RuleCatalogue.ActionKinds`
and bump the catalogue version for new draft validation. Existing stored rule
versions keep their recorded catalogue version and continue to execute their
existing actions; the new action is available only in a new rule version.
In the first implementation `report.generate` is exclusive within a rule: a
rule that contains `report.generate` must contain exactly one action and that
action must be `report.generate`. `RuleDefinitionValidator` rejects a
mixed-action or multi-action rule before enable or publish; there is no partial
execution or per-action isolation.

The action has a closed shape validated by
`RuleDefinitionValidator` and the host Reporting validation adapter:

- `target.projectId`: optional literal safe id. Required for a project-scoped
  report; omitted or null for an organization-scoped report.
- `fields` (literal values only):
  - required `reportKey` (safe reporting identifier)
  - required `definitionVersion` (positive integer literal)
  - required `templateKey` (safe reporting identifier)
  - required `templateVersion` (positive integer literal)
  - required `format` (`xlsx`, `docx` or `pdf`)
  - optional `timeZone` (bounded IANA zone literal)
  - optional `locale` (bounded locale literal)
- `inputs`: report parameter map. Keys must match parameters declared by the
  pinned definition. Values are scalar string, number or boolean literals
  converted with invariant canonical formatting; objects, arrays, nulls,
  expressions and path mappings are refused in v1. The map is bounded to the
  existing rule input-mapping limit of 16 entries
  (`RuleCatalogue.MaxConditions`, as enforced by
  `Rules.DefinitionValidator.Actions`), within the reporting limit of 50
  parameters. The validator's current restriction that inputs are allowed
  only for `workflow.run.request` is extended to allow them for
  `report.generate`, with the same 16-entry bound.

No new rule action field may read arbitrary event payload, prompt, secret or
file content. A scheduled or event-triggered report with dynamic event data
needs a future approved mapping contract; it is not part of this slice.

**Human reporting authority:** `report.generate` rules use the human who
creates and publishes the immutable rule version as
`rule_versions.reporting_authority_user_id` (§4.3). Rule validation and
execution require that user to exist, be active, be human and currently hold
the following permissions at dispatch and rendering. No interactive human
presence is required when the scheduled or Operations-triggered job executes;
the explicitly stored human authority must still be active and permitted.

- `reporting.generate` and `reporting.read` on the report scope;
- `project.read` and project scope membership for a project-scoped report; or
- `operations.read` for an organization-scoped report.

The Operations designated automation identity remains required for the rule
system identity, but it does **not** gain `reporting.generate`; the host never
executes reporting generation as that service identity. If the reporting
authority loses permission, becomes inactive or is removed, the action fails
visibly with `report.generation.forbidden` until a new authorized human
publishes a new rule version. Loss of the original authority does not prevent
another active human with `reporting.generate` on the relevant scope from
cancelling or managing an existing report job (§7.3).

**Rule automation policy:** `RuleAutomationPolicy.CanPerformAction` keeps its
existing checks for every other action kind. For `report.generate`, it does
not require `reporting.generate` on the designated automation service
principal. Instead, it calls the host-supplied reporting authority validator
with the rule version's `reporting_authority_user_id`, the organization and
the target project scope. The validator resolves the user as an active human
and checks the current reporting permissions listed above. Add
`IReportingRuleAuthorityValidator` and `ReportingRuleAuthorityValidator` in
`dotnet/src/StoryForge.App/Web/Reporting`; `OperationsEndpoints` and
`OperationsRuleRunner` inject the validator and pass it to the
`report.generate` branch of `RuleAutomationPolicy`. Both `ValidateRuleIdentity`
(at enable) and `OperationsRuleRunner` (before the action batch) use this one
rule; all other actions still check the automation identity. The host
validation adapter validates the pinned report reference, scope, format,
compatibility, parameter map and human authority at rule
validate/create/version/enable time. Operations core validates the closed
action shape, stores the authority column and enforces the human-only rule
management boundary; it does not read `reporting.db`.

**Scheduled report representation:** an Operations time rule with a
`report.generate` action is the schedule. It uses the existing non-relative
trigger kinds (fixed, interval and weekly with explicit zone), catch-up
policies, retry settings, lease/fencing and trigger history. Relative triggers
need an external anchor and event triggers need an event, so neither is a
calendar schedule occurrence. No package schedule metadata and no reporting
schedule table are added. #1152 reads these Operations rule/time-trigger
definitions through `IOperationsReportScheduleReader` and
`OperationsStore.ListReportScheduleOccurrences` using `RuleTimeSchedules`, the
current claimed slot `claimed_scheduled_for` and the next due slot
`next_due_at`. The occurrence projection must define current-slot, next-slot,
due/running and catch-up behavior consistently with the amended #1131
`dated-source-records.md`. Report-action rules must be excluded from the
existing generic `automation_trigger` calendar provider. The `report_schedule`
overlay requires both `operations.rules.read` and `reporting.read`, and new
overlays are opt-in; see §11 and the #1131 record.

### 5.4 Workflow step `report.generate@1.0.0`

**Decision:** add a platform host-mediated step type in
`WorkflowStepTypes.Platform` with version `1.0.0`. The first implementation
adds one shared host-step contract in Conductor/Core, injected once into
`WorkflowRunService`; `report.generate@1.0.0` is its first handler, and #1164
reuses the same seam. The step is declared like `human.approval@1.0.0` for
discovery and validation, and the host intercepts it through the shared
host-step handler before the Python runtime call. The Python runtime has no
report renderer and receives no reporting credentials. A fail-closed
contract-completeness handler is required; the host path never invokes it, and
the Python runtime handler-set test is updated with the shared contract.

Step contract:

- **Configuration (literal, bounded):** `reportKey`, `definitionVersion`,
  `templateKey`, `templateVersion`, `format`, optional `scope`
  (`project` default or `organization`), optional `timeZone`, optional
  `locale`.
- **Input:** optional `parameters` object. Its keys must match the pinned
  definition's declared parameters and its values must be scalar strings,
  numbers or booleans converted to canonical strings. No nested object, array,
  null, expression, template or secret reference is accepted.
- **Output:** required `generation` object with safe fields:
  `generationId`, `triggerKey`, `state` (`queued`), `reportKey`,
  `definitionVersion`, `templateKey`, `templateVersion`, `format`. The output
  contains queued-job identifiers and state only; it contains no artifact or
  document reference and no report bytes.
- **Host execution:** the shared host-step handler validates the configuration,
  resolves the scope from the run's project/organization, requires an active
  human `InitiatedByUserId` with the reporting authority for that scope, and
  requires null `ExecutingServiceIdentityId` and `ExecutingAgentId`; it then
  validates published versions and parameters and calls the same
  `ReportTriggerService`.
- **Human-only execution:** the run must have a real active human initiator
  with the required reporting permissions and no executing service identity or
  agent. A run started by a service identity, agent or automation identity
  cannot execute this step even if it carries a delegating user id; it fails
  with `report.generation.forbidden`. An automation workflow that needs a
  report uses the Operations `report.generate` rule action instead.
- **No blocking or rendering:** acceptance of the durable job makes the step
  succeed. The step does not poll for completion, hold the run worker lease,
  render bytes, write artifacts or read `reporting.db`. The report worker
  completes or fails the job independently.
- **Idempotency:** trigger key is
  `workflow:<runId>:<stepId>:<attempt>`. A replay of the same step attempt
  returns the existing job when the fingerprint matches. A new step attempt
  gets a new key and can create a new job; the attempt and source are recorded
  in provenance.
- **Cancellation:** cancelling the workflow run after acceptance does not
  cancel an already queued report job. Any active human with
  `reporting.generate` on the relevant organization/project/report scope may
  cancel a pending or running job through the Reporting cancellation path,
  with the cancellation actor and reason recorded in audit and the boundary
  defined in §7.3. The original initiator or authority is not required. A
  refused step creates no job.
- **Failure visibility:** validation/refusal fails the step with a safe
  diagnostic; the run records it in normal run events/diagnostics. A later
  render failure is visible in Reporting generation/trigger history and does
  not retroactively fail the workflow run.

Workflow package validation may check only the literal configuration grammar
and types. It cannot check `reporting.db`; current version/authority checks
happen in the host at run step execution. The workflow builder and contract
discovery show the step type through the existing step-type catalogue.

### 5.5 Trigger keys and idempotency summary

| Source | Trigger key | Dedupe mechanism | New attempt behavior |
| --- | --- | --- | --- |
| Operations time/event rule action | `rule:<ruleRunId>:<actionIndex>` | Unique rule run key (`trigger_or_event_key` / event key), unique `operations_report_outbox.request_key`, unique reporting trigger key and job idempotency key. | Rule-run retry keeps the same rule run/action key; same fingerprint reuses the job. |
| Workflow step | `workflow:<runId>:<stepId>:<attempt>` | Unique reporting trigger key and job idempotency key; unique workflow step attempt. | A new step attempt is a new trigger; a replay of the same attempt reuses the job. |

**Conflict behavior:** same trigger key + same request fingerprint returns the
existing generation and is not an error. Same trigger key + different
fingerprint fails with `report.idempotency.conflict` and creates no second job
or trigger row. A trigger record is immutable once accepted; changes require a
new rule version or a new workflow step attempt/run.

**Leases and race safety:** reporting job leases, expired lease recovery,
cancellation acknowledgement and audit outbox draining remain in
`ReportingGenerationService.RunWorkerOnce`. Operations rule runs and outbox
dispatch keep their existing 30-second leases and fencing. A stale dispatcher
or worker cannot commit a second report because reporting key uniqueness is
enforced in one immediate SQLite transaction.

## 6. Permissions, audit, local delivery and retention

### 6.1 Permissions and human-only boundaries

**Decision:** keep the existing human-only reporting boundaries and add only
the smallest trigger paths:

| Action | Permission and boundary |
| --- | --- |
| Create/version/validate/enable a rule with `report.generate` | Existing human-only `operations.rules.manage` plus the publishing human's current `reporting.generate`, `reporting.read` and project/organization read authority for the pinned report scope. The rule version stores that human as reporting authority and contains exactly one action, `report.generate`; mixed-action and multi-action rules are rejected at validation. |
| Publish/run a workflow package with `report.generate` | Package publication follows existing workflow write permissions. The report step runs only through the shared host-step seam with an active human run initiator, no executing service/agent identity, and the required reporting permissions on the resolved scope. |
| Manual report generate/refresh/regenerate | Existing human-only `reporting.generate` routes remain unchanged. |
| Cancel a pending or running report (manual or triggered) | Any active human with `reporting.generate` on the relevant organization/project/report scope; original initiator or authority is not required. Require a bounded reason from a closed set and audit the actor and reason; cancellation boundary and retention rules are in §7.3. |
| Read trigger list/detail | New routes require `reporting.read` on the organization or project scope; cross-organization ids return 404. Trigger DTOs contain only safe ids, versions, status, counts, timestamps and local output links. |
| Global cleanup | Host-operator only in this slice: the `reporting cleanup-snapshots` CLI and the automatic host-operator cleanup loop run global snapshot cleanup. No tenant cleanup/purge route is exposed to ordinary organization administrators. Reporting organization-specific deletion is an explicit future capability with proper isolation. |
| Definition/template/branding edits | Existing human-only `reporting.manage`; triggers cannot modify report definitions, templates, branding or providers. |

**Execution authority:** every accepted trigger request stores a human
authority user and uses that user as the frozen generation initiator. The
reporting worker's existing `HasWorkerAuthority` check re-checks the human's
current permissions before snapshot capture/render; dispatch also rechecks
the current stored authority and permissions. Scheduled and Operations
triggered jobs do not require an interactive human at execution. Workflow
steps require an active human `InitiatedByUserId` and null
`ExecutingServiceIdentityId`/`ExecutingAgentId`; a service or agent run never
gets reporting generation. Reporting generation is never authorized by a
service identity holding a role or token scope. This preserves the approved
`organization-rbac.md` rule while allowing background scheduled and workflow
side effects.

**Current-state checks at dispatch and render:** active organization, active
project, published compatible definition/template, locale/time zone,
parameters and authority are re-checked. Trigger refusal returns safe codes
and never leaks parameter values or cross-organization records. A
permission/state change between acceptance and render fails the job visibly;
it does not silently render with stale authority.

### 6.2 Audit contract

**Decision:** extend the closed reporting audit list and allowlists
additively; no free text, parameters, payloads, document bytes, paths,
secrets or signed URLs enter audit metadata. Every string metadata value uses
`ReportingAuditContract.SafeToken` (`^[A-Za-z0-9][A-Za-z0-9_.:+-]*$`); in
particular `sourceVersion` is a safe token and must not use `@`. Update
`ReportingAuditEvents.Definitions` and `ReportingAuditContract` validation
(including key classification for the new non-negative integer and token
fields) with tests for each new key.

- **Existing event extensions:**
  - `report.generation.requested` allows optional `triggerId`, `triggerKey`,
    `triggerKind`, `sourceType`, `sourceId`, `sourceVersion` and
    `authorityUserId`. `triggerKind` is `operations_rule` or `workflow_step`;
    `sourceType` is `operations_rule` or `workflow_run`; `triggerId` is the
    `rtr_...` id; the remaining values are bounded safe tokens.
  - `report.generated` and `report.generation.failed` allow optional
    `triggerId`, `triggerKey` and `triggerKind`.
  - `report.generation.cancelled` allows optional `triggerId`, `triggerKey`,
    `triggerKind`, `cancelledByUserId` and `reasonCode`. `reasonCode` is one of
    the closed cancellation reasons `user_request`, `authority_changed`,
    `duplicate_trigger`, `workflow_cancelled` or `operator_maintenance`.
  - Trigger-created `report.generation.requested` is written in the same
    reporting transaction/audit outbox as the job, so a crash cannot commit a
    job without its acceptance audit.
- **New `report.trigger.rejected`:** target type `report_trigger`, target id
  `triggerKey`. Required metadata: `triggerKind`, `triggerKey`, `sourceType`,
  `sourceId`, `scopeKind`, `errorCode` and `outcome = failure`. Optional
  metadata: `projectId`, `reportKey`, `sourceVersion` and `authorityUserId`.
  Used when a trigger is refused before a job exists (authority invalid,
  version not published, invalid scope/parameters or idempotency conflict).
  Mixed-action rules fail rule validation before a trigger exists and are not
  reported as trigger rejections. Never includes parameters. It has no
  generation id and is stored in `report_trigger_rejected_audit_outbox` rather
  than the existing non-nullable generation audit outbox.
- **New `report.cleanup.completed`:** because cleanup is a host-operator global
  operation and the reporting audit envelope requires an `organizationId`, the
  cleanup transaction writes one event per affected organization with that
  organization's discarded snapshot count. Required metadata:
  `expiredSnapshots` (non-negative integer), `cutoffAt` (canonical UTC safe
  token) and `outcome`. Target type `reporting_cleanup`, target id `host`. Add
  `expiredSnapshots` to the contract's non-negative integer keys and validate
  the token fields; the snapshot update and its audit outbox rows commit in
  one Reporting transaction, so audit failure rolls cleanup back.
- **Operations side:** the existing rule action audit records the action kind,
  `report_outbox` target id and safe result ids. The outbox dispatcher records
  a safe failure audit (`report_outbox` target id, reason code, attempts,
  final flag) when retries exhaust. It records the reporting `generationId`
  on success. No report parameter or row data enters Operations audit.

All reporting events retain the `reporting` audit category and existing
redaction/validation tests. Mandatory audit preflight occurs before accepting
a trigger or making a generation job visible; trigger dispatch failure due to
unavailable audit is retryable and creates no job. Rejected-trigger audit is
written in the same Reporting transaction as the refusal when Reporting is
available; an unavailable Reporting store leaves the Operations outbox row
retryable and creates no job. The existing audit drain loop drains both the
generation audit outbox and `report_trigger_rejected_audit_outbox`.

### 6.3 Local delivery and notification metadata

**Decision:** local delivery only. No outbound email, webhook, chat, signed
URL, SMTP or external storage is added.

- On completion, the report output is an existing project artifact
  (`AddReportGenerationArtifact`) or organization document
  (`AddOrganizationDocumentVersion`), with the existing owner scope, media
  type, filename, hash, download route and `report.document.downloaded` audit.
- Trigger metadata exposes local availability derived from the generation job:
  generation state, safe error code, output artifact id/version/hash when
  completed, and the existing authenticated `contentUrl` when available. It
  does not copy bytes or create a second download route.
- Notification metadata is limited to safe trigger/generation status fields:
  last trigger time, last state, last safe error code, last completion time
  and whether the local output is available. No new notification channel or
  delivery worker is added. Existing local UI history is the status surface.
- External delivery requires a separate approved design and child issues; it
  must not be implied by this trigger status.

### 6.4 Retention and cleanup policy

**Decision:** reuse the existing 30-day snapshot retention and artifact
ownership, and add bounded automatic host-operator snapshot cleanup for
trigger-created history. No tenant-facing cleanup or purge route is added in
this slice.

- **Snapshots:** every terminal trigger-created job expires its snapshot 30
  days after terminal state through the existing
  `ReportingLimits.SnapshotRetentionDays` and
  `ReportingStore.JobTransitions` behavior. Cleanup clears snapshot bytes and
  marks `snapshot_expired = 1`; generation records, requests (including private
  parameters), source references, trigger provenance, audit history and
  generated documents/artifacts remain. Regeneration after expiry is refused;
  refresh creates a new generation and snapshot.
- **Automatic cleanup:** the existing `RunReportingGenerationLoopAsync` (or
  its reporting worker tick) runs the global
  `CleanupExpiredSnapshots(now)` once per 24 hours, at most one bounded call
  per interval, and on startup when the last cleanup is older than 24 hours.
  It is idempotent, uses the existing store lock and transaction, writes one
  `report.cleanup.completed` audit event per affected organization, and never
  deletes documents or trigger provenance. It is a host-operator background
  job, not an organization-admin API. This replaces the previous manual-only
  operational note; the `reporting cleanup-snapshots` CLI remains available to
  the host operator, and no tenant cleanup API or tenant cleanup action is
  added.
- **Purged versus retained:** global cleanup purges only expired snapshot
  bytes (`report_snapshots.snapshot_bytes`) and sets the generation snapshot
  expiry flag. It retains report definitions, templates, branding, generation
  jobs, request rows and their private parameters, source references, trigger
  provenance, audit history and generated output artifacts/documents. Host-
  operator owner reset separately purges all Reporting-owned rows; see §4.5.
  Reporting organization-specific deletion and tenant lifecycle cleanup are
  explicitly deferred to a future capability with proper isolation; this slice
  does not expose a global purge to organization administrators.
- **Generated documents:** follow the existing owning project or organization
  artifact policy; this design adds no automatic age-based deletion of output
  documents. Existing artifact delete/archive behavior and its audit remain
  authoritative.
- **Trigger provenance and idempotency:** trigger rows remain as long as
  generation provenance remains and survive normal cleanup; host-operator
  owner reset purges them. No automatic trigger row deletion is added because
  deleting idempotency records while an outbox retry or restore is pending
  could create a duplicate job. A future job-retention issue must preserve
  tombstone/idempotency guarantees.
- **Operations report outbox:** pending and dispatching rows keep
  `parameters_json` until dispatch. The terminal transition (`dispatched` or
  `failed`) clears `parameters_json` in the same UPDATE. Before terminal
  failure the dispatcher reconciles with Reporting; an existing job makes the
  row `dispatched`. A truly unaccepted terminal failed row is visible in
  Operations and is not retried directly; a corrected rule run or new trigger
  occurrence creates a new row. `rule_run_actions.result_json`, Operations
  audit and business events never contain report parameters.
- **Backup and restore:** full-instance backup includes `reporting.db` and
  `operations.db`; a pending report outbox row can therefore contain report
  parameters until dispatch clears them. Backup remains encrypted and restore
  keeps keys and rows idempotent; no unencrypted export or log contains these
  values. Cleanup does not delete backup archives; after restoring an older
  backup, snapshot bytes that were already cleaned remain absent unless an
  older backup is restored.
- **Audit outbox:** delivered reporting audit outbox rows (accepted-generation
  and rejected-trigger outboxes) are deleted after submission using the
  existing drain behavior; failed drains retry. Cleanup audit events are
  written to the reporting audit outbox in the cleanup transaction.

## 7. Failure, retry and cancellation contracts

### 7.1 Failure classes and visibility

| Failure point | Result | Visibility |
| --- | --- | --- |
| Invalid trigger configuration at publish/validation | Rule version validation fails before enable; workflow step config is rejected at step validation; no job. | Safe validation error in Operations rule validation or workflow run diagnostic. |
| Mixed-action rule containing `report.generate` | Rule version validation fails before enable/publish; no action batch runs; no job. | Safe validation error in Operations rule validation. |
| Reporting authority missing/revoked/inactive or active project/report version invalid at dispatch | Trigger dispatch refused; no job. Scheduled/Operations triggers use the stored human authority without requiring interactive presence; workflow steps require an active human initiator and no executing service/agent. Operations outbox retries only if the refusal is transient; authority/validation refusal is terminal. | Reporting `report.trigger.rejected` audit; Operations outbox failure and exception work item. |
| Accepted job render authority/state re-check fails | Existing reporting job fails visibly with a safe code; no stale authority renders. | Reporting generation history, trigger status and `report.generation.failed` audit. |
| Reporting store temporarily unavailable or busy during outbox dispatch | Outbox stays pending/due with bounded exponential retry (same pattern as `OperationsOutboxDispatcher`, max 5 attempts). | Outbox attempts and failure audit; no duplicate job after recovery. |
| Workflow step refusal before acceptance | Step fails with safe diagnostic; workflow run fails without creating a job. | Run step diagnostics/events. |
| Accepted report job render failure | Existing reporting retry policy (default 3 attempts, max 5, retry only known retryable codes, existing backoff) and terminal `failed` state. | Reporting generation history, trigger status, `report.generation.failed` audit and safe error code. |
| Snapshot expired before retry/regenerate | Existing `report.snapshot.expired` path; refresh creates a new job/snapshot. | Generation detail and trigger detail show expired snapshot; refresh allowed. |
| Trigger disabled/deleted after job accepted | No new trigger occurrences; accepted job continues unless cancelled through reporting cancellation. | Operations trigger state and Reporting generation state. |
| Workflow run cancelled after acceptance | No new trigger from that run; accepted report job remains until reporting cancel/terminal state. | Run cancellation and separate trigger/generation status. |
| Snapshot cleanup failure | Worker loop records host loop failure and keeps data; next interval retries. | Diagnostics/host failure; no data loss. |

No failure may echo parameter values, row data, source snippets, raw HTTP
errors, filesystem paths or secrets. Use the existing reporting error contract
or a safe Operations reason code.

### 7.2 Retry and deduplication rules

- One trigger occurrence creates at most one generation job because the
  trigger key is unique in `report_generation_triggers` and the job
  idempotency key is unique in `report_generation_jobs`.
- A transient Operations outbox failure keeps the row `pending` or
  `dispatching` and retries with the same outbox row, request key and trigger
  key. If a previous dispatch committed the job but its response was lost, the
  next dispatch returns the existing `generationId`, marks the outbox
  dispatched and clears `parameters_json`. Before a terminal `failed` decision
  the dispatcher reconciles with Reporting by trigger key; an existing job
  makes the row `dispatched` and clears parameters. Only when no job exists does
  the row become terminal `failed` (clearing `parameters_json`, with one safe
  failure audit and exception work item and no business event), and it is not
  retried directly; after the cause is fixed, a new rule run or trigger
  occurrence creates a new row and request key.
- Retrying a failed rule run uses the existing rule run identity and action
  index. If the rule run retry creates no new trigger occurrence, it cannot
  create a second report job. A genuinely new scheduled slot or new event
  occurrence is a new trigger key and creates a new job.
- The reporting worker retries a job using the existing snapshot and job
  lease; retries do not create new trigger rows or new provenance records.
- A workflow step replay of the same attempt uses the same trigger key. A new
  attempt gets a new key; the design does not hide a new attempt's report as a
  duplicate.

### 7.3 Cancellation

- **Who may cancel:** any active human with `reporting.generate` on the
  relevant organization, project or report scope may cancel a pending
  (`queued`) or `running` report, whether manual or triggered. The original
  initiator or original reporting authority is not required. This replaces
  the current initiator-only `CancelGeneration` service check; the human-only
  route permission and scope check still apply.
- **Cancellation boundary:** cancellation is accepted only before the job
  reaches a terminal state (`completed`, `failed` or `cancelled`). The existing
  cancellation request flag, worker stop checks before render and write, and
  lease fencing apply; a cancelled worker cannot commit a partial artifact. If
  the job is already terminal, cancellation returns the current state without
  erasing a completed report, deleting output artifacts or bypassing retention.
  Normal snapshot/source retention cleanup remains unchanged.
- **Audit:** the cancellation request requires a bounded reason from the
  closed set (`user_request`, `authority_changed`, `duplicate_trigger`,
  `workflow_cancelled`, `operator_maintenance`). The
  `report.generation.cancelled` audit records the authenticated cancellation
  actor and that reason code; free-text notes are not written to reporting
  audit. The worker acknowledgement path keeps recording the final outcome.
- **Loss of original authority:** if the stored reporting authority loses
  permission, becomes inactive or is removed, future scheduled dispatch and
  rendering still fail visibly until an authorized human publishes a new rule
  version, but another active human with `reporting.generate` on the scope can
  cancel or manage the existing job.
- Disabling or cancelling a trigger stops future occurrences only. It does not
  cancel accepted jobs. The reporting history shows any remaining job, and an
  authorized human can cancel it.

## 8. API, UI and CLI outline

### 8.1 Reporting API additions (#1149)

All routes use the existing problem-details/error contract and scope checks.

| Route | Permission | Use |
| --- | --- | --- |
| `GET /api/organizations/{organizationId}/reporting/triggers` | `reporting.read` | Bounded list of organization-scoped report triggers, newest first; optional `reportKey`, `triggerKind`, `state`, `limit`; no parameters or payloads. |
| `GET /api/organizations/{organizationId}/reporting/triggers/{triggerRecordId}` | `reporting.read` | One organization trigger with pinned report reference, source, authority id, timestamps, generation summary and local output availability. |
| `GET /api/projects/{projectId}/reporting/triggers` | `reporting.read` on project | Bounded list of project-scoped report triggers for the project; project membership alone never grants organization document access. |
| `GET /api/projects/{projectId}/reporting/triggers/{triggerRecordId}` | `reporting.read` on project | One project trigger; cross-scope or cross-organization ids return 404. |

No cleanup HTTP route is added for organizations in this slice. Host
operators use the existing CLI and the automatic host loop for global snapshot
cleanup; ordinary organization administrators cannot call a global purge.
Reporting organization-specific deletion and tenant lifecycle cleanup are an
explicit future capability with proper isolation.

Existing generation list/detail/download/refresh/regenerate/cancel routes stay
compatible. The cancel route keeps its human-only `reporting.generate` policy
but its service check changes from initiator-only to any active human with
`reporting.generate` on the report scope, with a bounded reason code and audit
actor/reason as defined in §7.3. `ReportGenerationDto` may gain optional
safe trigger summary fields or a joined `trigger` object; existing clients
ignore unknown optional fields. No new public receiver/callback route is added.
No route lets a caller create a trigger outside Operations rules or workflow
packages.

### 8.2 Reporting UI (#1149)

- Extend `ReportGenerationHistory` and `ProjectReportsPanel` with trigger
  provenance: source kind (rule/workflow), pinned report/template/format,
  trigger time, state, safe error code and local download availability.
- Add a report trigger list/detail view or tab on `ReportingPage` with
  filters by report key, source kind and state, empty/loading/error states,
  and links back to the Operations rule/run or workflow run where visible.
- Add no tenant cleanup action or purge control in the first slice. Cleanup
  is host-operator-only through the CLI and automatic host loop;
  Reporting organization-specific cleanup/purge is a future capability with
  proper isolation.
- Keep accessible names, keyboard operation, responsive layouts, component
  tests, browser E2E for trigger history and local output, and accessibility
  scan coverage consistent with the existing reporting UI.

### 8.3 Operations UI (#1147)

- Extend the closed rule action editor for `report.generate`: project scope
  select (optional), pinned report/template/version/format literals and bounded
  parameter entries (maximum 16). Show validation errors next to the action and
  explain the human reporting authority requirement. Treat `report.generate`
  as exclusive: selecting it removes or disallows other action kinds in the
  first implementation, and the editor rejects a mixed-action rule save.
- In rule/run/trigger views, show the outbox generation target, attempts,
  failure code and links to the reporting generation when dispatch succeeds.

### 8.4 Workflow builder/step UI (#1148)

- Expose `report.generate@1.0.0` through step discovery and the generic step
  editor with the literal config and `parameters` input. Package validation
  checks grammar only; the shared host-step handler checks runtime authority,
  no executing service/agent identity, and published versions at execution.
  Help text states that the step returns a queued report job id, not a ready
  document.

### 8.5 CLI

- Keep `StoryForge.App reporting cleanup-snapshots --data <dir> [--json]` as a
  host-operator-only global cleanup command and route it through the same store
  method and per-organization `report.cleanup.completed` audit path.
- No new report-trigger CLI is required in this slice; operations rule and
  workflow commands remain the configuration interfaces. Operator and admin
  guides must describe the global cleanup scope, what is purged and retained,
  and the host-operator-only boundary.

## 9. Threat model, limits and controls

- **Privilege escalation:** a service identity, agent or workflow package
  cannot gain reporting generation. Workflow steps require an active human run
  initiator and no executing service/agent identity; scheduled and
  Operations-triggered jobs use the explicitly stored human authority from the
  published rule version and re-check that authority and its permissions at
  dispatch and render, without requiring interactive human presence. The
  Operations automation identity is not used as the reporting actor.
  `report.generate` is exclusive in a rule, so mixed-action rules cannot create
  a partial-execution path. Loss of the original authority blocks future
  dispatch/render until an authorized rule version is published, but another
  active authorized human can manage an existing job.
- **Cross-organization leakage:** trigger source ids, report keys, project ids,
  trigger record ids and generation ids are organization-scoped; mismatches
  return 404/refused with no data. Audit and DTOs carry only safe ids/tokens.
- **Sensitive data:** parameters remain private request data; snapshots retain
  the existing `restricted` field refusal and sensitivity ceiling; audit,
  trigger status, lists and logs never contain parameters, row values, report
  bytes, prompts or secrets. Audit strings use bounded safe tokens with no
  `@`; cancellation reason is a closed code, and the authenticated actor is
  recorded. No new external network destination is added.
- **Schedule abuse:** Operations time triggers keep minimum 60-second interval,
  maximum catch-up limit 5, bounded retries and leases; report jobs keep
  per-organization worker concurrency (one runnable job per organization per
  tick), 60-second render timeout, 16 MB snapshot cap and 25 MB output cap.
- **Trigger storms:** closed action counts (max 8 actions per rule), one outbox
  row per rule action, unique trigger keys and idempotency prevent duplicate
  jobs from retries. No report trigger emits Operations business events, so
  event rules cannot recursively trigger reports.
- **Tampering and replay:** rule versions are immutable; workflow package
  snapshots are immutable; published report/template versions are immutable;
  idempotency key conflicts are refused; restore preserves keys.
- **Cancellation authority misuse:** any active human with `reporting.generate`
  on the relevant scope may cancel a pending or running job, but only before a
  terminal state. Scope checks, the bounded reason code, actor/reason audit,
  worker lease fencing and retention rules prevent erasing a completed report or
  bypassing retention; loss of the original authority does not prevent another
  authorized human from managing the job.
- **Cleanup isolation:** global cleanup is host-operator-only; no tenant route
  lets an ordinary organization administrator run global purge. Cleanup purges
  only expired snapshot bytes and keeps generation/provenance tombstones;
  organization-specific deletion/tenant lifecycle is deferred and does not reuse
  the global path.
- **Failure containment:** invalid or refused trigger creates no job; render
  failure creates no visible partial artifact; cleanup keeps generation and
  provenance tombstones; terminal outbox failure is reconciled with Reporting
  first and emits no business event.
- **Limits:** pinned versions only; max 50 report parameters; max 16 rule
  action input mappings; max 8 actions; max 50 recent triggers returned per
  list request (existing list limit pattern); workflow step parameter object
  uses the existing workflow input bounds.

## 10. Acceptance mapping for issue #1130

| Acceptance item | Decision in this record |
| --- | --- |
| Choose trigger boundary and reuse reporting worker, outbox, snapshots, lineage and existing Operations/workflow triggers. | §3 chooses Operations time/event rules for schedules/events and a host-mediated workflow step for run-time side effects. §4 routes both into the existing reporting job worker, worker leases, snapshots, artifact/document output and lineage. |
| Avoid two schedulers. | §3 and §5.3 keep the sole schedule authority in Operations `triggers`, `RuleTimeSchedules`, `OperationsTimerLoop` and `trigger_fires`; no report schedule table, timer loop or package schedule. #1152 reads current-slot `claimed_scheduled_for` and next-due `next_due_at` occurrence rules from this representation and excludes report rules from the generic `automation_trigger` provider; both Operations and Reporting permissions are required for the report overlay, and new overlays are opt-in. |
| Trigger references to published report/template version, parameters, scope and authority. | §5.1 pins report/template versions, format, scope, parameters, time zone and locale; validates scope/authority at configuration, dispatch and render. §5.3 and §5.4 define the two trigger configs; `report.generate` rules reject mixed actions, scheduled triggers use stored human authority, and workflow triggers require an active human initiator with no executing service/agent. |
| Idempotency/dedup, leases, cancellation, failure visibility and audit. | §5.5 defines deterministic keys and fingerprints; §4.2/§4.3 define unique rows, rejected-trigger audit outbox and outboxes; §6.2 defines audit events; §7 defines retries, reconciliation before terminal failure, lease-fenced cancellation with actor/reason audit and failure visibility. |
| Local artifact/document delivery and notification metadata versus external delivery deferred. | §6.3 keeps local authenticated download through existing artifact/document routes and safe status metadata; all external delivery is explicitly deferred. |
| Retention/cleanup for trigger-generated snapshots and outputs. | §6.4 keeps 30-day snapshot expiry, adds bounded automatic host-operator global expired-snapshot cleanup in the existing reporting loop and CLI, exposes no tenant cleanup/purge route, purges only snapshot bytes while retaining generations, requests, provenance and audit, keeps generated outputs under existing owner policy, and documents reset/backup/restore interaction in §4.5. |
| Permission re-checks and human-only boundaries for definitions versus generation. | §6.1 keeps definition/template/branding and manual generation human-only; trigger configuration is human-only in its owning module; scheduled/Operations triggers use the stored human authority without requiring interactive presence; workflow steps require an active human initiator and no executing service/agent; execution re-checks authority/permissions at dispatch and render; service/agent identities cannot generate reports; cancellation uses any active human with scope permission and records actor/reason. |
| Follow-up issues small, independently testable, no paid service. | §11 splits #1146–#1149 by capability with dependencies; all work is local-first and uses existing SQLite/artifact/Operations/Reporting components. |

## 11. Mapping to child implementation issues

All child issues stay blocked until the amended records have been reviewed,
the dependency relationships have been updated, and the maintainer explicitly
approves implementation. The scope notes below are the amended scope, not an
implementation authorization.

| Issue | Owns | Depends on | Tests / evidence expected |
| --- | --- | --- | --- |
| #1146 — Trigger provenance, idempotency keys and retention policy | `reporting.db` migration 5 with `report_generation_triggers` and `report_trigger_rejected_audit_outbox`; `ReportingStore.Triggers.cs`; host `ReportTriggerService` over narrow Reporting contracts; atomic job+request+trigger+accepted-audit creation; trigger-key/fingerprint conflict; safe source-version token; trigger read store methods; reporting audit extensions for trigger metadata, cancellation actor/reason and `report.trigger.rejected`/`report.cleanup.completed`; trigger-aware cancellation available to any active human with `reporting.generate` on the report scope, with closed reason code and actor/reason audit; host-operator-only automatic global snapshot cleanup in the reporting worker loop, per-organization cleanup audit and existing CLI; host-operator Reporting `PurgeAllData()` reset hook; backup/restore/reset/retention docs updates. No Operations rule action, workflow step, new HTTP trigger route or UI; the existing cancel route/audit behavior is updated. | Existing reporting store/service/worker, backup and audit patterns. | Store/service tests for duplicate/reused key vs conflict, authority/version refusal, safe audit allowlist/redaction/rejected-trigger outbox, migration/backup/restore/reset, cleanup idempotence/per-org audit, cancellation permission/reason/actor and lease fencing; no duplicate job on replay. |
| #1147 — Operations report-generation rule action | Closed `report.generate` rule action and catalogue-version bump; mixed-action and multi-action validation rejection; single-action exclusive report rules; host validation adapter for pinned report/template/format/parameters (max 16 inputs) and publishing-human authority; immutable reporting authority on rule versions; `operations.db` `operations_report_outbox` migration; transaction insertion in rule action batch; lease/retry dispatcher integrated with the existing outbox loop; reconciliation with Reporting before terminal failure; success/failure action results, audit and one terminal exception work item without a business event; host-operator `PurgeAllData()` includes `operations_report_outbox`, `rule_runs` and `rule_run_actions`; organization-scoped purge/tenant lifecycle for these new rows is deferred; Operations UI rule action editor and run/trigger visibility. | #1146 host trigger service and read/write contract. | Rule validation tests for shape, scope, versions, parameters, authority, mixed-action/multi-action rejection and cross-organization denial; action batch atomicity; outbox dispatch retry/replay, reconcile-before-failure and terminal failure without event recursion; rule retry dedupe; host integration tests; UI tests for exclusive action form and run visibility. |
| #1148 — Host-mediated report generation workflow step | Shared host-step contract in Conductor/Core, injected once into `WorkflowRunService` (first implementation; #1164 reuses it); `report.generate@1.0.0` platform step definition; host interception before Python runtime; fail-closed Python handler and exact handler-set test; literal config and `parameters` validation; active human run-initiator authority, scope checks and refusal of executing service/agent identities; deterministic `workflow:<runId>:<stepId>:<attempt>` submission; safe queued-job output (`generationId`, `triggerKey`, state) and diagnostics, no artifact/document reference or bytes; contract discovery and workflow validation/UI representation; no Python rendering or reporting DB access. | #1146 host trigger service and contracts; owns the shared host-step contract that #1164 must reuse. | Contract/validator tests; host step handler tests for project/organization scope, service/agent refusal, active human initiator requirement, version/parameter refusal, duplicate replay and new attempt; workflow run tests for success/refusal and no inline render; Python fail-closed/handler-set tests; package validation tests; UI/contract discovery if changed. |
| #1149 — Report trigger status and local delivery in Reporting UI/API | Organization/project trigger list/detail routes with `reporting.read`; safe trigger DTOs joined with generation and local output availability; ReportingPage/ProjectReportsPanel trigger provenance, trigger view and local output link; API/UI tests, browser E2E and accessibility coverage; operator/admin guide updates for trigger history and local output. No tenant cleanup API or UI action: host-operator global cleanup remains CLI/background only and organization-specific cleanup is deferred. | #1146 trigger store/service; #1147 and #1148 trigger producers and trigger read/list shapes. | Route authorization/scope/404 tests; DTO leak tests (no parameters/bytes); component tests for loading/empty/error/permission states; browser E2E for trigger status and local download; accessibility checks; no cleanup endpoint/UI assertions. |
| #1152 — Report schedule occurrences for calendar overlays | Add read-only `IOperationsReportScheduleReader`/`OperationsStore.ListReportScheduleOccurrences` in `StoryForge.Operations`; expose fixed, interval and weekly report schedule occurrences using `RuleTimeSchedules`, current slot `claimed_scheduled_for` and next slot `next_due_at` with the amended #1131 due/running/catch-up rules; enabled report-action rules only; return safe report versions, zone, status, deep link `/operations/rules?trigger={triggerId}` and `canEditInOwner`; exclude report-action rules from the generic `automation_trigger` calendar provider and require both `operations.rules.read` and `reporting.read` for the `report_schedule` overlay. No public HTTP route in #1152; #1153's opt-in calendar provider uses this port through the existing `GET /api/calendar/entries` route. No schedule store in Calendar or Reporting. | #1147 report rule/action representation, this #1130 record, and the amended #1131 dated-source-records design record; #1153 consumes the port and opt-in overlay contract. | Schedule occurrence boundary tests for fixed/interval/weekly triggers, current/next slots, time zones/DST, enabled report actions and due/running/catch-up states, excluded relative/event/disabled/failed/cancelled states, generic-provider exclusion, deep links, `canEditInOwner` and both-permission checks; no duplicated scheduler or calendar route. |

**Dependency order:** all child issues remain blocked until the amended records
are reviewed, dependencies are updated, and implementation is explicitly
approved. After that: #1146 first; #1147 and #1148 can proceed in parallel
after #1146 (#1148 owns the shared host-step contract that #1164 must reuse);
#1149 follows #1146, #1147 and #1148; #1152 follows #1147 and the amended
#1131 record; #1153 follows #1152. No child issue adds external delivery, a
report scheduler, package-level schedules, a new renderer or a new credential
store.

## 12. Risks and reopen conditions

**Risks and mitigations:**

- **Human authority becomes stale:** scheduled rules keep working only while
  the stored human authority remains active and permitted; no interactive human
  is required at execution. Failure is visible and a new authorized human
  republishes the rule version. Loss of original authority does not prevent
  another active human with `reporting.generate` on scope from cancelling or
  managing an existing job. This is deliberate: it avoids silently equating
  service-identity permissions with human-only report generation.
- **Outbox-to-reporting gap:** both stores are SQLite and separate. The durable
  outbox plus reporting idempotency key and fingerprint closes the crash gap;
  before terminal failure the dispatcher reconciles with Reporting, and a
  terminal failure creates an exception without emitting a recursive business
  event. The design does not claim a distributed transaction.
- **Broader cancellation authority:** any active human with
  `reporting.generate` on the relevant scope can cancel a pending/running job
  without being the original initiator/authority. Scope checks, a closed reason
  code, audit actor/reason, lease fencing, terminal-state no-op and retention
  rules limit misuse while allowing handover and administrative management.
- **Operator surprise on cleanup policy:** automatic global snapshot cleanup
  changes the previous manual-only operational note, and cleanup is
  host-operator-only (no tenant API/UI). This amendment updates
  `docs/operator-guide.md`, `docs/admin-guide.md` and
  `docs/install-and-upgrade.md` to state the current manual CLI plus the
  implemented automatic cleanup; cleanup remains bounded,
  idempotent, purges only expired snapshot bytes and does not touch documents
  or provenance. Organization-specific deletion is explicitly deferred.
- **Workflow step expectations:** the step submits a queued job and returns ids
  and state only. The UI/help text must state this so workflow authors do not
  assume a ready download on the next step.
- **Schedule visibility:** calendar overlays depend on #1147/#1152 exposing the
  report action/trigger representation, excluding report rules from the generic
  automation provider and enforcing both Operations and Reporting permissions
  with opt-in overlays. #1152 must not create a second schedule record.

**Reopen this design if:**

- external delivery (email, webhook, chat, signed URL) becomes required;
- workflow steps must wait for report completion or consume report bytes;
- a trigger needs dynamic event payload mapping beyond literal parameters;
- triggers must run without a stored human authority or under a service
  identity;
- report jobs need age-based deletion or stricter trigger-provenance retention;
- organization-specific deletion/tenant lifecycle cleanup becomes required and
  needs an isolated organization-scoped purge rather than the host-operator
  global cleanup path;
- multi-instance workers, shared cleanup leases or SaaS shared-state readiness
  are required;
- Operations schedule semantics need recurrence rules that `RuleTimeSchedules`
  cannot express.
