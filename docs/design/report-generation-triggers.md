# Scheduled and triggered report generation

Status: **proposed design record for issue #1130**. Written against `main` at
`3d064d8` on 2026-12-27. This is design-only: it adds no runtime code, database
migration, API route, UI or dependency. The record awaits approval. Child
issues #1146–#1149 and dependent issue #1152 stay blocked until the record is
approved and the recorded scope amendments are applied.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the proposed choice for review. A later approval decides it.

Related documents: [document and reporting services](document-reporting-services.md),
[document reporting Phase 0 decisions](document-reporting-phase0-decisions.md),
[business operations layer](business-operations-layer.md),
[business operations Phase 0 decisions](business-operations-phase0-decisions.md),
[declarative workflows](declarative-workflows.md),
[platform webhooks](platform-webhooks.md),
[organization and RBAC](organization-rbac.md),
[security audit](security-audit.md), [target architecture](architecture.md),
[platform calendar](platform-calendar.md), [operator guide](../operator-guide.md),
[administrator guide](../admin-guide.md),
[full-instance backup](../reports/full-instance-backup.md),
[reporting POC evidence](../reports/reporting-poc-evidence.md),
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
Trigger execution never uses an automation service identity as the reporting
authority. Each trigger records a human reporting authority, and the host
re-checks that human's current permissions before every trigger dispatch and
before every render.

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
- Letting report parameters or workflow packages contain SQL, templates,
  expressions, prompts, URLs or secrets.
- Automatic age-based deletion of generated documents.
- Calendar overlay implementation in this record (child #1152 uses this record
  and #1147).

## 2. Existing evidence

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Reporting store | `dotnet/src/StoryForge.Reporting/ReportingStore.cs` opens `reporting.db` and applies ordered migrations 1–4 for definitions, template versions, generation jobs, snapshots, source references, branding, project template overrides, generation requests and the generation audit outbox. | Add one additive migration for trigger provenance and idempotency. Keep jobs, requests, snapshots, source references and artifact ownership unchanged. |
| Generation jobs and worker | `ReportingGenerationService.RequestGeneration`, `RefreshGeneration` and `RegenerateGeneration` create durable jobs with an `Idempotency-Key`, canonical request fingerprint, pinned report/template/format, frozen initiator identity, parameters, `asOf`, time zone and locale. `ReportingGenerationService.RunWorkerOnce` claims jobs with leases, recovers expired leases, reuses snapshots and retries bounded failures. | Trigger submissions call one shared trigger entry point that creates the same job and request record. The worker remains the only renderer executor. |
| Job policies and states | `ReportingStore.Records.cs` defines `ReportingGenerationJobStates` (`queued`, `running`, `completed`, `failed`, `cancelled`) and `ReportingJobPolicies` (`DefaultMaxAttempts = 3`, `MaxAttempts = 5`, `DefaultLeaseSeconds = 120`, `MaxRetryDelaySeconds = 3600`). `ReportingStore.Jobs.cs` owns `CreateGenerationJob`, `ClaimGenerationJob` and `RecoverExpiredGenerationJobs`; `ReportingStore.JobTransitions.cs` owns completion, failure, cancellation request and cancellation acknowledgement. | Reuse all states, retry bounds, lease fencing and cancellation acknowledgement. Do not add a second job table or state machine. |
| Request idempotency | `report_generation_jobs` has `UNIQUE (organization_id, idempotency_key)` and stores `request_fingerprint`; `CreateGenerationJob` returns an existing job when the key and fingerprint match and throws `report.idempotency.conflict` when the fingerprint differs. `ReportGenerationRequestValidator.Fingerprint` hashes canonical request fields with SHA-256. | Trigger request keys become the job idempotency keys. The same key and fingerprint reuse the job; a different fingerprint is a visible conflict. |
| Worker authority re-check | `ReportingGenerationService.Mapping.cs` rebuilds `FrozenPrincipal` from the stored request and `HasWorkerAuthority` re-checks active status and `reporting.generate`, `reporting.read`, `project.read` or `operations.read` before snapshot capture and render. | Trigger requests store a real human reporting authority as the initiator. Existing worker authority re-check then covers trigger jobs without weakening permissions. |
| Snapshots and lineage | `ReportingGenerationService.Snapshots.cs` captures a canonical bounded snapshot, rejects restricted fields, writes `report_snapshots` and `report_source_references`; `ReportingGenerationService.Worker.cs` writes project artifacts or organization documents, records artifact edges and reconciles pending artifacts. `ReportingStore.Snapshots.cs` expires snapshots 30 days after terminal state and `CleanupExpiredSnapshots` clears only snapshot bytes. | Trigger jobs use the same snapshot, source references, output artifact/document and lineage path. Trigger provenance stores only identifiers and safe metadata, never parameters, rows or document bytes. |
| Reporting worker host loop | `dotnet/src/StoryForge.App/Web/WebCommand.cs` starts `RunReportingGenerationLoopAsync` with a 250 ms period, calls `RunWorkerOnce("host-reporting-worker", ...)` and records host loop failures. | Reuse this loop for bounded automatic snapshot cleanup timing and unchanged job processing. Do not add another host timer loop. |
| Manual snapshot cleanup | `dotnet/src/StoryForge.App/ReportingCommand.cs` implements `StoryForge.App reporting cleanup-snapshots --data <dir> [--json]`; `docs/operator-guide.md` and `docs/admin-guide.md` say cleanup is manual and not scheduled. | Keep the CLI and make it call the same store cleanup. This design proposes bounded automatic cleanup for expired snapshots and records the policy change for approval. |
| Reporting API and permissions | `ReportingGenerationEndpoints.cs` exposes organization/project preview, generate, refresh, regenerate, cancel, list, detail and download routes. `RbacAuthorization.Reporting.cs` marks preview/generate/refresh/regenerate/cancel `reporting.generate` with `humanOnly: true`; read routes use `reporting.read`. `RbacCatalog.cs` grants `reporting.generate` to Owner, Administrator, Manager and Contributor, but `docs/design/organization-rbac.md` says service identities and agents cannot exercise it. | Keep definition/template/branding management human-only. Add trigger read routes with `reporting.read` and cleanup with human-only `reporting.manage`. Trigger configuration remains in its owning human-only surface. |
| Reporting audit | `ReportingAuditEvents.cs` defines a closed event list (`report.generation.requested`, `report.generated`, `report.generation.failed`, `report.generation.cancelled`, document read/download); `ReportingAuditContract.cs` validates allowed metadata keys and rejects free text; the worker writes audit through `report_generation_audit_outbox` and `DrainGenerationAuditOutbox`. | Extend the closed reporting audit list and safe metadata for trigger provenance and cleanup. Insert trigger-request audit in the same reporting transaction or fail before accepting the trigger. |
| Operations triggers and rules | `StoryForge.Operations/Rules.cs` defines the closed `phase3-v1` catalogue with event/time triggers, conditions and action kinds. `RuleTimeSchedules.cs` handles fixed, interval, weekly local-time with explicit IANA zone and relative time references. `OperationsStore.TimeTriggers*.cs` owns durable due rows, catch-up policies (`latest`, `skip`, `all`), retry, leases and `trigger_fires`. `OperationsTimerLoop.cs` wakes `OperationsRuleRunner.ProcessTimeTriggersOnceAsync`; the host starts the loop once. | Scheduled reports reuse Operations time triggers and schedule math. Event-triggered reports reuse Operations event rules and rule runs. No report schedule table or report timer loop is added. |
| Operations execution and outbox | `OperationsRuleRunner.cs` claims rule runs with leases, validates the designated automation identity, pre-checks action permissions, applies the action batch atomically and writes rule run actions. `OperationsStore.RuleActions.Workflows.cs` writes `operations_outbox` with request key `rule:<ruleRunId>:<actionIndex>` inside the action transaction. `OperationsOutboxDispatcher.cs` leases and dispatches with bounded retries and failure audit/business events. | Copy the durable-outbox shape for the new `report.generate` action. The rule action transaction writes a report outbox row with a deterministic key; the dispatcher calls the reporting trigger boundary. |
| Operations failure visibility | `OperationsRuleRunner.FailRun` sets a failed rule/trigger state and creates an exception work item; `OperationsStore.TimeTriggers.Completion.cs` schedules bounded retry; `OperationsOutboxDispatcher` records outbox failures. | Failed report dispatch and failed report generation must remain visible without pretending the render succeeded. The report outbox adds a terminal failure path that creates an Operations exception work item and safe audit event. |
| Workflow step boundary | `WorkflowStepTypes.Platform` in `dotnet/src/StoryForge.Core/Workflows/WorkflowStepTypes.cs` defines supported step types; `WorkflowStepTypeCatalog` validates definitions. `WorkflowRunService.cs` runs each step, handles `human.approval` in the host before the runtime call, enforces timeouts and writes `run_steps`/`run_events`. `WorkflowRunRecord.InitiatedByUserId` records the initiating user. `IHostRunStarter.cs` is the existing host boundary for starting runs from other modules. `src/inference/workflow/handlers.py` keeps a contract-completeness stub for host-owned approval. | Add a host-mediated `report.generate@1.0.0` step that is intercepted in the C# host like approval. Python never renders a report, never reads `reporting.db` and never receives a reporting credential. |
| Reporting UI | `ui/src/pages/ReportingPage.tsx` shows Definitions, Templates, Branding and Generation history; `ui/src/components/reporting/ReportGenerationHistory.tsx` lists generation jobs and details; `ProjectReportsPanel.tsx` embeds project reporting. | Extend the generation history and add trigger/local-delivery/cleanup views in #1149. No new top-level navigation destination is required. |
| Backup and restore | `dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService.cs` includes `reporting.db` in the encrypted full-instance backup set. Reporting snapshots and artifact metadata are included per `docs/design/document-reporting-phase0-decisions.md`. | Trigger provenance lives in `reporting.db` and the report outbox lives in `operations.db`; both are covered by full-instance backup and restore. Restore keeps trigger keys and generation ids stable so retries remain idempotent. |
| Calendar schedule gap | `docs/design/platform-calendar.md` records that reporting has no schedule or due date and that scheduled report occurrences are a read-only overlay gap. | #1152 reads report schedule occurrences from the Operations trigger definition/read model added by #1147. It does not create a second schedule store. |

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
- **Reporting** owns `ReportTriggerService`, trigger provenance,
  idempotency/fingerprint checks, the generation job/request, snapshots,
  renderers, local outputs, lineage, trigger status reads and cleanup.
- **Workflow** owns run state, steps, events, approvals and the host step
  interception point. It calls a host interface for the report step; it does
  not reference Reporting internals.
- **Host** (`StoryForge.App`) wires the interfaces together. It implements the
  reporting trigger service, the operations rule validation adapter, the report
  outbox dispatcher and the workflow report-step handler.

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
   rule version.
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
5. `ReportTriggerService` validates current state and authority, then creates
   the reporting job, generation request and `report_generation_triggers` row
   in one `reporting.db` transaction. If the same trigger key already exists
   with the same fingerprint, it returns the existing job; a different
   fingerprint returns `report.idempotency.conflict`.
6. The outbox row is marked dispatched with the returned `generationId`. On a
   transient failure it stays retryable. On a terminal refusal it becomes
   failed and the dispatcher records a safe audit event and one Operations
   exception work item.
7. The reporting worker claims the job, re-checks the frozen human authority,
   captures/reuses the snapshot, renders, writes the project artifact or
   organization document, records lineage, and writes reporting audit through
   the existing audit outbox. Trigger and generation history show the result
   and local download availability.

**Workflow-triggered report:**

1. A human starts a workflow run. The run records `InitiatedByUserId` in
   `WorkflowRunRecord`.
2. The run reaches a `report.generate@1.0.0` step. The host intercepts the
   step before calling `_runtime.ExecuteAsync`, validates the pinned report
   reference, scope, parameters and current human initiator authority, and
   calls the same `ReportTriggerService`.
3. On acceptance, the host records the step result with safe outputs
   `{generationId, triggerKey, state}` and continues the workflow. The report
   job runs later on the reporting worker. The step does not render or wait.
4. On refusal or validation failure, the host fails the step with a safe
   diagnostic code and the workflow run follows its normal failure path. No
   report job exists when validation fails before acceptance.

### 4.2 `reporting.db` migration

**Decision:** add migration 5 in `ReportingStore.cs` with one new table. Keep
existing tables and constraints unchanged.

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
  (`id@version` or the numeric rule version as text) for provenance.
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
- The existing `report_generation_audit_outbox` stores the accepted trigger
  audit event when needed. No new audit table is created.

**Store operations (new file `ReportingStore.Triggers.cs`):**

- `CreateTriggeredGeneration(ReportTriggerRequest, ReportGenerationRequestInput,
  ReportGenerationJobRequest, now)` creates the job, request, trigger row and
  optional audit outbox row in one immediate transaction. It reuses the same
  validation and fingerprint rules as `CreateGenerationJob`.
- `GetTrigger`, `GetTriggerByKey`, `ListTriggers` (organization and project
  scope, bounded limit) and `ListTriggersForGeneration` read safe metadata.
- `DeleteExpiredSnapshots` remains `CleanupExpiredSnapshots`; trigger rows are
  not deleted by snapshot cleanup.
- Migration/backup tests cover a trigger row and its generation across
  backup/restore and expired-snapshot cleanup.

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
  retry returns the existing generation and then clears them.
- Extend `OperationsOutboxDispatcher` with a second bounded pass for
  `operations_report_outbox` in its existing host tick. The existing outbox
  loop is the only wake-up; no sibling dispatcher or new timer loop is added.
  The pass claims due rows with leases, calls the host trigger service and
  completes/fails the row.
- A terminal outbox failure records a safe Operations audit event, emits the
  existing outbox-failure pattern and creates one exception work item through
  `OperationsStore.CreateWorkItem` so failures are visible in the existing
  Operations failures view. It does not mark the already-committed rule run
  actions as succeeded silently. A terminal failed outbox row is not retried
  directly; after the cause is fixed, a new rule run or trigger occurrence
  creates a new row and request key.
- Existing rule-run retries reuse the same rule run identity, request key and
  report trigger key. The reporting store's idempotency check returns the
  existing job if the first dispatch succeeded before a crash.
- `reporting_authority_user_id` is the immutable reporting authority for a
  rule version that contains `report.generate`. The host writes the creator's
  user id when that human creates the version; versions without that action
  write NULL, and existing versions keep NULL. The immutable `rule_versions`
  row keeps the value unchanged; several `report.generate` actions in one
  version share this one authority. The store and host reject a report action
  version with a null or non-human authority.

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

**Decision:** keep the existing backup/restore ownership:

- Full-instance backup includes `reporting.db` and `operations.db`. The new
  trigger table and report outbox are therefore covered by the existing
  encrypted full-instance backup/restore.
- Restore preserves trigger keys, generation ids, rule run ids, outbox request
  keys and artifact ids. An in-flight report job recovers through the existing
  reporting lease recovery; an in-flight report outbox row retries through its
  leased dispatch path.
- Report snapshot cleanup does not delete trigger provenance, generation jobs
  or source references. Full-instance reset clears both databases through the
  existing reset path.
- Organization removal/reset keeps the existing module purge contracts. The new
  trigger rows follow `reporting.db` lifecycle; the report outbox follows
  `operations.db` purge. No cross-database delete is added.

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
  existing rule mapping limit of 24 entries, within the reporting limit of 50
  parameters.

No new rule action field may read arbitrary event payload, prompt, secret or
file content. A scheduled or event-triggered report with dynamic event data
needs a future approved mapping contract; it is not part of this slice.

**Human reporting authority:** `report.generate` rules use the human who
creates the immutable rule version as `rule_versions.reporting_authority_user_id`
(§4.3). Rule validation and execution require that user to exist, be active,
be human and currently hold:

- `reporting.generate` and `reporting.read` on the report scope;
- `project.read` and project scope membership for a project-scoped report; or
- `operations.read` for an organization-scoped report.

The Operations designated automation identity remains required for the rule
system and for the other actions. It does **not** gain
`reporting.generate`; the host never executes reporting generation as that
service identity. If the reporting authority loses permission, becomes
inactive or is removed, the action fails visibly with
`report.generation.forbidden` until a new authorized human publishes a new
rule version.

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
`OperationsStore.ListReportScheduleOccurrences` using `RuleTimeSchedules` and
the durable `next_due_at`; see §11 and the #1131 dated-source-records record.

### 5.4 Workflow step `report.generate@1.0.0`

**Decision:** add a platform host-mediated step type in
`WorkflowStepTypes.Platform` with version `1.0.0`. It is declared like
`human.approval@1.0.0` for discovery and validation, but the C# host intercepts
it before the Python runtime call. The Python runtime has no report renderer
and receives no reporting credentials. A contract-completeness handler may be
added only if the runtime registry requires one; the host path never invokes
it.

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
  `definitionVersion`, `templateKey`, `templateVersion`, `format`.
- **Host execution:** validate the configuration, resolve the scope from the
  run's project/organization, validate the run's human initiator
  (`InitiatedByUserId`) currently holds the reporting authority for that
  scope, validate published versions and parameters, then call the same
  `ReportTriggerService`.
- **Human-only execution:** the run must have a real active human initiator
  with the required reporting permissions. A run started by a service
  identity, agent or automation identity cannot execute this step; it fails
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
  cancel an already queued report job. The job can be cancelled through the
  Reporting cancellation path. A refused step creates no job.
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
| Create/version/validate/enable a Operations rule with `report.generate` | Existing human-only `operations.rules.manage` plus the publishing human's current `reporting.generate`, `reporting.read` and project/organization read authority for the pinned report scope. The rule version stores that human as reporting authority. |
| Publish/run a workflow package with `report.generate` | Package publication follows existing workflow write permissions. The report step runs only with an active human run initiator who has the required reporting permissions on the resolved scope. No service-initiated run gets reporting generation. |
| Manual report generate/refresh/regenerate/cancel | Existing human-only `reporting.generate` routes remain unchanged. |
| Read trigger list/detail | New routes require `reporting.read` on the organization or project scope; cross-organization ids return 404. Trigger DTOs contain only safe ids, versions, status, counts, timestamps and local output links. |
| Manual cleanup endpoint | Human-only `reporting.manage` on the organization. CLI requires operator filesystem access as today. |
| Definition/template/branding edits | Existing human-only `reporting.manage`; triggers cannot modify report definitions, templates, branding or providers. |

**Execution authority:** every accepted trigger request stores a human
authority user and uses that user as the frozen generation initiator. The
reporting worker's existing `HasWorkerAuthority` check then re-checks the
human's current permissions before snapshot capture/render. Reporting
generation is never authorized by a service identity holding a role or token
scope. This preserves the approved `organization-rbac.md` rule while allowing
background scheduled and workflow side effects.

**Current-state checks at dispatch and render:** active organization, active
project, published compatible definition/template, locale/time zone,
parameters and authority are re-checked. Trigger refusal returns safe codes
and never leaks parameter values or cross-organization records. A
permission/state change between acceptance and render fails the job visibly;
it does not silently render with stale authority.

### 6.2 Audit contract

**Decision:** extend the closed reporting audit list and allowlists
additively; no free text, parameters, payloads, document bytes, paths,
secrets or signed URLs enter audit metadata.

- **Existing event extensions:** allow optional safe trigger keys on
  `report.generation.requested`, `report.generated`,
  `report.generation.failed` and `report.generation.cancelled`:
  `triggerId`, `triggerKey`, `triggerKind`, `sourceType`, `sourceId`,
  `sourceVersion`, `requestedByAuthorityUserId` (exact allowlist to be added
  in #1146; values are safe ids/tokens). Trigger-created `GenerationRequested`
  is written in the reporting transaction/audit outbox so a crash cannot
  commit a job without its acceptance audit.
- **New `report.trigger.rejected`:** safe metadata with `triggerKind`,
  `triggerKey`, `sourceType`, `sourceId`, `reportKey` (if known), `scopeKind`,
  optional `projectId`, `errorCode` and `outcome = failure`. Used when a
  trigger is refused before a job exists (authority invalid, version not
  published, invalid scope/parameters, idempotency conflict). Never includes
  parameters.
- **New `report.cleanup.completed`:** safe metadata with `expiredSnapshots`
  count, `cutoffAt` (canonical UTC token) and `outcome`; used by the cleanup
  command/API and automatic cleanup.
- **Operations side:** the existing rule action audit records the action kind,
  `report_outbox` target id and safe result ids. The outbox dispatcher records
  a safe failure audit (`report_outbox` target id, reason code, attempts,
  final flag) when retries exhaust. It records the reporting `generationId`
  on success. No report parameter or row data enters Operations audit.

All reporting events retain the `reporting` audit category and existing
redaction/validation tests. Mandatory audit preflight occurs before accepting
a trigger or making a generation job visible; trigger dispatch failure due to
unavailable audit is retryable and creates no job.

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
ownership, and add bounded automatic snapshot cleanup for trigger-created
history.

- **Snapshots:** every terminal trigger-created job expires its snapshot 30
  days after terminal state through the existing
  `ReportingLimits.SnapshotRetentionDays` and
  `ReportingStore.JobTransitions` behavior. Cleanup clears snapshot bytes and
  marks `snapshot_expired = 1`; generation records, source references, trigger
  provenance and audit history remain. Regeneration after expiry is refused;
  refresh creates a new generation and snapshot.
- **Automatic cleanup:** the existing `RunReportingGenerationLoopAsync` (or
  its reporting worker tick) runs `CleanupExpiredSnapshots(now)` once per 24
  hours, at most one bounded call per interval, and on startup when the last
  cleanup is older than 24 hours. It is idempotent, uses the existing store
  lock and transaction, writes at most one safe `report.cleanup.completed`
  audit event, and never deletes documents or trigger provenance. This
  replaces the previous manual-only note after approval; the existing CLI and
  the new cleanup API remain available for operators.
- **Generated documents:** follow the existing owning project or organization
  artifact policy; this design adds no automatic age-based deletion of output
  documents. Existing artifact delete/archive behavior and its audit remain
  authoritative.
- **Trigger provenance and idempotency:** trigger rows remain as long as
  generation provenance remains. No automatic trigger row deletion is added
  because deleting idempotency records while an outbox retry or restore is
  pending could create a duplicate job. A future job-retention issue must
  preserve tombstone/idempotency guarantees.
- **Operations report outbox:** pending and dispatching rows keep
  `parameters_json` until dispatch. The terminal transition (`dispatched` or
  `failed`) clears `parameters_json` in the same UPDATE. A terminal failed row
  is visible in Operations and is not retried directly; a corrected rule run
  or new trigger occurrence creates a new row. `rule_run_actions.result_json`,
  Operations audit and business events never contain report parameters.
- **Backup:** full-instance backup includes `operations.db`; a pending report
  outbox row can therefore contain report parameters until dispatch clears
  them. Backup remains encrypted and restore keeps the row idempotent; no
  unencrypted export or log contains these values.
- **Audit outbox:** delivered reporting audit outbox rows are deleted after
  submission using the existing drain behavior; failed drains retry.

## 7. Failure, retry and cancellation contracts

### 7.1 Failure classes and visibility

| Failure point | Result | Visibility |
| --- | --- | --- |
| Invalid trigger configuration at publish/validation | Rule version validation fails before enable; workflow step config is rejected at step validation; no job. | Safe validation error in Operations rule validation or workflow run diagnostic. |
| Reporting authority missing/revoked or active project/report version invalid at dispatch | Trigger dispatch refused; no job. Operations outbox retries only if the refusal is transient; authority/validation refusal is terminal. | Reporting `report.trigger.rejected` audit; Operations outbox failure and exception work item. |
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
  dispatched and clears `parameters_json`. A terminal `failed` row clears
  `parameters_json` and is not retried directly; after the cause is fixed, a
  new rule run or trigger occurrence creates a new row and request key.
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

- A trigger-created job can be cancelled while `queued` or `running` by an
  active human with `reporting.generate` on its scope, including its authority
  user. The existing cancellation request flag, worker stop checks and
  `report.generation.cancelled` audit path apply. Existing manual-job cancel
  behavior (initiator) is unchanged.
- Disabling or cancelling a trigger stops future occurrences only. It does not
  cancel accepted jobs. The reporting history shows any remaining job, and an
  authorized human can cancel it.
- Cancellation acknowledgement is fenced by the existing reporting lease; a
  cancelled worker cannot commit a partial artifact. Snapshot and source
  provenance remain until normal retention cleanup.

## 8. API, UI and CLI outline

### 8.1 Reporting API additions (#1149)

All routes use the existing problem-details/error contract and scope checks.

| Route | Permission | Use |
| --- | --- | --- |
| `GET /api/organizations/{organizationId}/reporting/triggers` | `reporting.read` | Bounded list of organization-scoped report triggers, newest first; optional `reportKey`, `triggerKind`, `state`, `limit`; no parameters or payloads. |
| `GET /api/organizations/{organizationId}/reporting/triggers/{triggerRecordId}` | `reporting.read` | One organization trigger with pinned report reference, source, authority id, timestamps, generation summary and local output availability. |
| `GET /api/projects/{projectId}/reporting/triggers` | `reporting.read` on project | Bounded list of project-scoped report triggers for the project; project membership alone never grants organization document access. |
| `GET /api/projects/{projectId}/reporting/triggers/{triggerRecordId}` | `reporting.read` on project | One project trigger; cross-scope or cross-organization ids return 404. |
| `POST /api/organizations/{organizationId}/reporting/cleanup` | `reporting.manage`, human-only | Run bounded expired-snapshot cleanup for the organization or host provider; require `Idempotency-Key`; return `{expiredSnapshots, cutoffAt}`; write `report.cleanup.completed` audit. |

Existing generation list/detail/download/refresh/regenerate/cancel routes stay
compatible. `ReportGenerationDto` may gain optional safe trigger summary fields
or a joined `trigger` object; existing clients ignore unknown optional fields.
No new public receiver/callback route is added. No route lets a caller create a
trigger outside Operations rules or workflow packages.

### 8.2 Reporting UI (#1149)

- Extend `ReportGenerationHistory` and `ProjectReportsPanel` with trigger
  provenance: source kind (rule/workflow), pinned report/template/format,
  trigger time, state, safe error code and local download availability.
- Add a report trigger list/detail view or tab on `ReportingPage` with
  filters by report key, source kind and state, empty/loading/error states,
  and links back to the Operations rule/run or workflow run where visible.
- Add a human-only cleanup action for `reporting.manage` users, with
  confirmation, busy state, result count and error notice.
- Keep accessible names, keyboard operation, responsive layouts, component
  tests, browser E2E for trigger history/local output/cleanup, and accessibility
  scan coverage consistent with the existing reporting UI.

### 8.3 Operations UI (#1147)

- Extend the closed rule action editor for `report.generate`: project scope
  select (optional), pinned report/template/version/format literals and bounded
  parameter entries. Show validation errors next to the action and explain the
  human reporting authority requirement.
- In rule/run/trigger views, show the outbox generation target, attempts,
  failure code and links to the reporting generation when dispatch succeeds.

### 8.4 Workflow builder/step UI (#1148)

- Expose `report.generate@1.0.0` through step discovery and the generic step
  editor with the literal config and `parameters` input. Package validation
  checks grammar only; runtime authority and published versions are checked by
  the host at execution.

### 8.5 CLI

- Keep `StoryForge.App reporting cleanup-snapshots --data <dir> [--json]` and
  route it through the same store method and cleanup audit path.
- No new report-trigger CLI is required in this slice; operations rule and
  workflow commands remain the configuration interfaces.

## 9. Threat model, limits and controls

- **Privilege escalation:** a service identity or workflow package cannot gain
  reporting generation. Trigger requests carry a human authority that is
  re-checked at dispatch and render. Operations automation identity is not used
  as the reporting actor.
- **Cross-organization leakage:** trigger source ids, report keys, project ids,
  trigger record ids and generation ids are organization-scoped; mismatches
  return 404/refused with no data. Audit and DTOs carry only safe ids/tokens.
- **Sensitive data:** parameters remain private request data; snapshots retain
  the existing `restricted` field refusal and sensitivity ceiling; audit,
  trigger status, lists and logs never contain parameters, row values, report
  bytes, prompts or secrets. No new external network destination is added.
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
- **Failure containment:** invalid or refused trigger creates no job; render
  failure creates no visible partial artifact; cleanup keeps generation and
  provenance tombstones.
- **Limits:** pinned versions only; max 50 report parameters; max 24 rule
  action parameter mappings; max 8 actions; max 50 recent triggers returned per
  list request (existing list limit pattern); workflow step parameter object
  uses the existing workflow input bounds.

## 10. Acceptance mapping for issue #1130

| Acceptance item | Decision in this record |
| --- | --- |
| Choose trigger boundary and reuse reporting worker, outbox, snapshots, lineage and existing Operations/workflow triggers. | §3 chooses Operations time/event rules for schedules/events and a host-mediated workflow step for run-time side effects. §4 routes both into the existing reporting job worker, worker leases, snapshots, artifact/document output and lineage. |
| Avoid two schedulers. | §3 and §5.3 keep the sole schedule authority in Operations `triggers`, `RuleTimeSchedules`, `OperationsTimerLoop` and `trigger_fires`; no report schedule table, timer loop or package schedule. #1152 reads this representation. |
| Trigger references to published report/template version, parameters, scope and authority. | §5.1 pins report/template versions, format, scope, parameters, time zone and locale; validates scope/authority at configuration, dispatch and render. §5.3 and §5.4 define the two trigger configs. |
| Idempotency/dedup, leases, cancellation, failure visibility and audit. | §5.5 defines deterministic keys and fingerprints; §4.2/§4.3 define unique rows and outboxes; §6.2 defines audit events; §7 defines retries, leases, cancellation and failure visibility. |
| Local artifact/document delivery and notification metadata versus external delivery deferred. | §6.3 keeps local authenticated download through existing artifact/document routes and safe status metadata; all external delivery is explicitly deferred. |
| Retention/cleanup for trigger-generated snapshots and outputs. | §6.4 keeps 30-day snapshot expiry, adds bounded automatic expired-snapshot cleanup in the existing reporting loop, keeps manual CLI/API cleanup, retains trigger provenance and leaves output artifacts under existing owner policy. |
| Permission re-checks and human-only boundaries for definitions versus generation. | §6.1 keeps definition/template/branding and manual generation human-only; trigger configuration is human-only in its owning module; execution uses frozen human reporting authority re-checked at dispatch and render; service/agent identities cannot generate reports. |
| Follow-up issues small, independently testable, no paid service. | §11 splits #1146–#1149 by capability with dependencies; all work is local-first and uses existing SQLite/artifact/Operations/Reporting components. |

## 11. Mapping to child implementation issues

The child issues stay blocked until this record is approved. The scope notes
below are proposed amendments to apply after approval.

| Issue | Owns | Depends on | Tests / evidence expected |
| --- | --- | --- | --- |
| #1146 — Trigger provenance, idempotency keys and retention policy | `reporting.db` migration 5 and `report_generation_triggers`; `ReportingStore.Triggers.cs`; `ReportTriggerService` host entry point; atomic job+request+trigger creation; trigger-key/fingerprint conflict behavior; trigger read store methods; reporting audit event extensions and `report.trigger.rejected`; trigger-linked cancellation rule; automatic bounded snapshot cleanup in the reporting worker loop plus existing CLI; backup/restore and retention docs updates. No Operations rule action, workflow step, HTTP route or UI. | Existing reporting store/service/worker, backup and audit patterns. | Store tests for duplicate/reused key vs conflict, authority/version refusal, migration/backup/restore, cleanup idempotence, audit allowlist/redaction; service tests for frozen human authority and no duplicate job on replay. |
| #1147 — Operations report-generation rule action | Closed `report.generate` rule action and catalogue-version bump; host validation adapter for pinned report/template/format/parameters and publishing-human authority; immutable reporting authority on rule versions; `operations.db` `operations_report_outbox` migration; transaction insertion in rule action batch; lease/retry dispatcher integrated with the existing outbox loop; success/failure action results, audit and terminal exception work item; Operations UI rule action editor and run/trigger visibility. | #1146 host trigger service and read/write contract. | Rule validation tests for shape, scope, versions, parameters, authority and cross-organization denial; action batch atomicity; outbox dispatch retry/replay and terminal failure tests; rule retry dedupe; host integration tests; UI tests for action form and run visibility. |
| #1148 — Host-mediated report generation workflow step | `report.generate@1.0.0` platform step definition; host interception before Python runtime; literal config and `parameters` validation; human run-initiator authority and scope checks; deterministic `workflow:<runId>:<stepId>:<attempt>` submission; safe step output/diagnostics; contract discovery and workflow validation/UI representation; no Python rendering or reporting DB access. | #1146 host trigger service and contracts. | Step contract/validator tests; host step handler tests for project/organization scope, authority refusal for service-initiated runs, version/parameter refusal, duplicate replay and new attempt; workflow run tests for success/refusal and no inline render; package validation tests; UI/contract discovery if changed. |
| #1149 — Report trigger status, local delivery and cleanup in Reporting UI/API | Organization/project trigger list/detail routes with `reporting.read`; safe trigger DTOs joined with generation and local output availability; human-only `POST .../reporting/cleanup` with `reporting.manage` and audit; ReportingPage/ProjectReportsPanel trigger provenance, trigger view, local output link and cleanup action; API/UI tests, browser E2E and accessibility coverage; operator/admin guide updates. | #1146 trigger store/service and cleanup policy; #1147 and #1148 trigger producers and trigger read/list shapes. | Route authorization/scope/404 tests; DTO leak tests (no parameters/bytes); cleanup auth/idempotency/audit tests; component tests for loading/empty/error/permission states; browser E2E for trigger status, local download and cleanup; accessibility checks. |
| #1152 — Report schedule occurrences for calendar overlays | Add the read-only `IOperationsReportScheduleReader`/`OperationsStore.ListReportScheduleOccurrences` port in `StoryForge.Operations`; expose fixed, interval and weekly report schedule occurrences (enabled rules, trigger status `scheduled` or `due`) from `RuleTimeSchedules` and `next_due_at`; return safe report versions, zone, status, deep link `/operations/rules?trigger={triggerId}` and `canEditInOwner`. No public HTTP route in #1152; #1153's calendar provider uses this port through the existing `GET /api/calendar/entries` route. No schedule store in Calendar or Reporting. | #1147 report rule/action representation, this #1130 record, and the #1131 dated-source-records design record. | Schedule occurrence boundary tests for fixed/interval/weekly triggers, time zones/DST, enabled `scheduled`/`due` states only, excluded relative/event/disabled/failed/cancelled states, deep links, `canEditInOwner` and permissions; no duplicated scheduler or calendar route. |

**Dependency order:** #1146 first; #1147 and #1148 can proceed in parallel
after #1146; #1149 follows #1146, #1147 and #1148; #1152 follows #1147 and
the approved #1131 record. No child issue adds external delivery, a report
scheduler, package-level schedules, a new renderer or a new credential store.

## 12. Risks and reopen conditions

**Risks and mitigations:**

- **Human authority becomes stale:** scheduled rules keep working only while
  the stored human authority remains active and permitted. Failure is visible
  and a new authorized human republishes the rule version. This is deliberate:
  it avoids silently equating service-identity permissions with human-only
  report generation.
- **Outbox-to-reporting gap:** both stores are SQLite and separate. The durable
  outbox plus reporting idempotency key and fingerprint closes the crash gap;
  the design does not claim a distributed transaction.
- **Operator surprise on cleanup policy:** automatic snapshot cleanup changes
  the current manual-only operational note. Approval must update
  `docs/operator-guide.md` and `docs/admin-guide.md`; cleanup remains bounded,
  idempotent and does not touch documents or provenance.
- **Workflow step expectations:** the step submits a job and does not wait for
  the document. The UI/help text must state this so workflow authors do not
  assume a ready download on the next step.
- **Schedule visibility:** calendar overlays depend on #1147 exposing the
  report action/trigger representation. #1152 must not create a second
  schedule record.

**Reopen this design if:**

- external delivery (email, webhook, chat, signed URL) becomes required;
- workflow steps must wait for report completion or consume report bytes;
- a trigger needs dynamic event payload mapping beyond literal parameters;
- triggers must run without a stored human authority or under a service
  identity;
- report jobs need age-based deletion or stricter trigger-provenance retention;
- Operations schedule semantics need recurrence rules that `RuleTimeSchedules`
  cannot express.
