# Dated source records for milestones, approval deadlines and scheduled deliverables

Status: proposed design record for issue #1131, written against `main` at
`3d064d8` on 2026-12-27. This is design-only. The record remains proposed
awaiting maintainer approval; child issues #1150–#1153 stay blocked until the
record is approved and the decisions are recorded. No implementation is
included.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the proposed choice for review. A later approval decides it.

Related documents: [platform calendar](platform-calendar.md),
[platform webhooks](platform-webhooks.md),
[business operations layer](business-operations-layer.md),
[business operations Phase 0 decisions](business-operations-phase0-decisions.md),
[organization and RBAC](organization-rbac.md),
[workflow organization scoping](workflow-organization-scoping.md),
[backlog index](../backlog/README.md), and
[documentation index](../README.md).

## 1. Summary

**Goal:** give the unified calendar real dates to show for project milestones,
deliverable target dates, workflow approval deadlines and report schedules
without creating a second schedule store or inventing dates.

The design adds only the smallest dated source records that each owning module
needs:

1. **Projects/Conductor** own project milestones and deliverable target dates
   in `runs.db`, beside the existing project and run tables.
2. **Workflows/Conductor** own approval deadlines on the pending approval round
   and keep the approval decision record. A package declares a relative
   deadline; the host records the resulting instant and display zone when the
   gate opens.
3. **Operations** owns report schedules through the #1130/#1147 rule action and
   time trigger; **Reporting** owns report definitions and generation. This
   design does not create a reporting scheduler or a new schedule table. It
   defines the read-only contract that #1152 exposes from Operations rule and
   trigger records.
4. **The calendar module** remains a read-only consumer. `calendar.db` gains no
   dated-source tables and no recurrence engine. New permission-checked
   `ICalendarEntryProvider` implementations project the owner records for the
   requested window.

**Primary constraint:** the local-first install must keep working with no new
service, account or paid dependency. A missing date stays missing. The calendar
must never infer a milestone from project `createdAt`/`updatedAt`, a deliverable
date from an artifact timestamp, an approval deadline from `waiting_for_approval`
age, or a report schedule from a generation timestamp.

**Key decisions at a glance:**

| Id | Decision |
| --- | --- |
| D1 | Dates live in the owning module; the calendar reads owner read models only. |
| D2 | Project milestones and deliverable target dates are date-only all-day records with an explicit IANA zone. |
| D3 | Deliverable target dates attach to an existing declared workflow output; they do not create a second deliverable definition or completion state. |
| D4 | Approval deadlines are relative step configuration (`dueInSeconds`) materialized per approval round as UTC instants; they never auto-reject or expire a run. |
| D5 | Report schedules reuse the #1130/#1147 representation and Operations time-trigger scheduling; #1152 exposes occurrences only and adds no schedule store or recurrence engine. |
| D6 | All dated records are display-only for reminders in this slice. No new notification scheduler, email or push delivery is added. |
| D7 | Calendar overlays are read-only, permission-checked and deep-link to the owning module; edit and decision actions stay in the owner. |
| D8 | Existing projects, runs, archives and API clients remain compatible; new tables/columns are additive and nullable or defaulted. |

## 2. Existing evidence

Paths are relative to the repository root.

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Project model and store | `dotnet/src/StoryForge.Core/Projects/ProjectRecord.cs` defines `ProjectRecord` with `ProjectId`, `Name`, `Status`, `SettingsJson`, `RootDirectory`, `CreatedAt`, `UpdatedAt`, `OwnerUserId` and `OrganizationId`. `dotnet/src/StoryForge.Conductor/Projects/ProjectStore.cs` creates `projects` in `runs.db`, adds columns with idempotent `AddColumn`, and reads/writes `ProjectRecord`. | Add project milestone and deliverable target records beside `projects`; keep the project row and existing ETag semantics unchanged. |
| Project API and validation | `dotnet/src/StoryForge.App/Web/Projects/ProjectEndpoints.cs` exposes list, create, get, patch, archive, restore and `GET /api/projects/{projectId}/approvals`. `ProjectModels.cs` defines `ProjectDetailDto`, `ProjectSummaryDto`, `ProjectUpdateRequestDto` and `ProjectApprovalDto`. `ProjectApi.cs` applies `ProjectEtags`/`If-Match` checks on project writes. | Reuse the `project.read`/`project.update` route policies, ETag conventions, audit recorder and rollback pattern for new project subresources. |
| Project backup | `dotnet/src/StoryForge.Conductor/Projects/ProjectBackup.cs` copies a fixed `ProjectTables` list: `projects`, `runs`, `run_steps`, `run_feedback`, `run_events`, `approvals`, `run_artifacts`, `project_artifacts`, `project_artifact_edges`, `project_uploads`. Export skips a table absent in an older database; import creates an absent table from the archive. | Add new project/approval tables to `ProjectTables` so single-project archives keep them; keep format version 1 additive. |
| Deliverables | `ui/src/lib/deliverables.ts` derives project deliverables from declared workflow outputs and latest project artifact versions. `ui/src/components/ProjectDeliverables.tsx` renders them at `#project-deliverables`. `ReportingProjectDataProviders.cs` resolves `project.deliverable` from published package outputs and artifacts. There is no deliverable table, owner record or due date. | Attach target dates to the declared output identity `(projectId, workflowId, workflowVersion, outputName)`; do not invent a second deliverable store. |
| Workflow approvals | `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs` defines `WorkflowRunRecord`, step records and `WorkflowApprovalRecord` (decision, actor, note, decided time, round). `WorkflowRunService.cs` pauses a run in `waiting_for_approval`, uses `PendingApprovalStep`, records decisions with `RecordApproval`, and supports `approved`, `rejected` and `changes_requested`. `WorkflowRunStore.cs` owns `runs`, `run_steps`, `run_events` and `approvals`; `ListPendingApprovals` derives pending step and waiting time, and `GetPendingStepId` reads the latest `run.waiting_for_approval` event. | Add an additive `approval_rounds` table and optional due metadata; do not change decision semantics or move approvals to another store. |
| Approval step contract | `dotnet/src/StoryForge.Core/Workflows/WorkflowStepTypes.cs` declares `human.approval` `1.0.0` with configuration fields `prompt`, `allowReject`, `noteRequired`, `allowChanges` and `reviseStep`. `WorkflowStepValidator.ValidateConfiguration` refuses unknown keys and validates integer ranges. | Add optional `dueInSeconds` and `dueTimeZone` fields and validation; existing packages without them stay valid. |
| Pending approval views | `dotnet/src/StoryForge.App/Web/Workflows/WorkflowRunModels.cs` has `WorkflowRunDetailDto.PendingStepId`/`PendingPrompt`; `ProjectApi.Approvals` maps `ProjectPendingApprovalRecord` to `ProjectApprovalDto` with `AgeSeconds` and run link. `WorkflowRunEndpoints.cs` records `run.decision.recorded` under `workflows` audit and uses `ApprovalReview` plus `approve` scope. | Extend pending views with optional due/overdue metadata; leave the decision route, authorization and audit unchanged. |
| Calendar provider contract | `dotnet/src/StoryForge.App/Web/Calendar/CalendarEntriesModels.cs` defines `CalendarEntryTypes` (`native_event`, `commitment`, `work_item`, `decision`, `reservation`, `automation_trigger`), `PlatformCalendarEntryDto`, `CalendarEntryCandidate`, `CalendarProviderOutcome` and `ICalendarEntryProvider`. `CalendarEntriesService.cs` runs providers in parallel with a timeout, caps entries per source and returns `sourceStatus[]`. `CalendarEntryIdentity.cs` owns stable ids and the closed action vocabulary. | Add four entry types and providers that return the existing envelope; reuse caps, partial status and `EditableInCalendar:false`. |
| Operational providers | `CalendarOperationalProviders.cs` shows the pattern: permission check, bounded owner query, source reference, safe title, deep link, server-computed allowed actions and `SourceVersion`. `CalendarAutomationTriggerEntryProvider` projects `nextDueAt` with status `scheduled`/`due` and links to `/operations/rules?trigger={id}`. | Follow this pattern; add project and approval providers beside the Operations providers and a reporting schedule provider only after #1152. |
| Calendar query and UI | `CalendarEntriesEndpoint.cs` registers providers and validates filters; `CalendarEntriesQueryParser.cs` accepts a closed `sources` list; `CalendarDetailPanel.tsx`, `CalendarViews.tsx`, `ui/src/pages/calendar/calendarDisplay.ts` and `ui/src/api/calendarApi.types.ts` render sources, statuses, deep links and allowed actions. `CalendarEntriesApiTests.cs` checks the closed action vocabulary and provider behavior. | Extend the closed source enum, labels, permissions and action labels; keep the query range cap (93 days) and 2000-entry source cap. |
| Time zone and DST policy | `dotnet/src/StoryForge.Core/Time/PlatformTimeZones.cs` validates IANA names and resolves nonexistent local times forward and repeated local times to the first occurrence. `PlatformTimeZones` is already used by the calendar and Operations schedule code. | Use this one helper for all new date/zone validation and local-day boundaries; never use the host OS zone. |
| Operations triggers and schedule math | `dotnet/src/StoryForge.Operations/Rules.cs` defines closed trigger kinds (`event`, `time`), time schedules and `RuleTriggerRecord` with `Enabled`, `Status`, `NextDueAt` and scheduling fields. `RuleTimeSchedules.cs` computes initial and next recurring UTC slots from fixed, interval or weekly days/local time/IANA zone. `OperationsStore.TimeTriggers*` runs the durable timer and records `trigger_fires`; `OperationsStore.Calendar.cs` has `ListCalendarTriggers`. | Reuse the Operations trigger worker and `RuleTimeSchedules`; do not add a second scheduler or a calendar recurrence implementation. |
| Reporting generation | `dotnet/src/StoryForge.Reporting/ReportDefinitionModels.cs` defines published report definitions with parameters, bindings, template reference and scope. `ReportingStore.cs` stores definitions, templates, generation jobs, requests, snapshots and source references. `ReportGenerationJobRequest` requires report/template versions, format and `IdempotencyKey`; `ReportingGenerationService` validates scope, permissions, parameters and fingerprints. | Report schedule firing reuses `ReportingGenerationService`/`ReportingStore`; #1152 only projects scheduled occurrences from the approved schedule owner. |
| RBAC and audit | `dotnet/src/StoryForge.App/Security/RbacCatalog.cs` defines `project.read`, `project.update`, `project.archive`, `project.restore`, `approval.review`, `calendar.read`, `reporting.read`, `reporting.generate` and the role/scope sets. `RbacAuthorization.cs` requires registered route policies; calendar routes are human-only. `AuditContract.cs` has `projects`, `workflows`, `reporting` and `calendar` categories. | Reuse existing permissions and audit categories; no new role or broad permission is needed. |
| Full-instance backup | `FullInstanceBackupService.cs` snapshots `runs.db`, `app.db`, `operations.db`, `reporting.db`, `calendar.db`, `webhooks.db`, `audit.db`, `inference.db` and `rate-limits.db`. Restore validates project/calendar references when tables exist. | New project and approval tables are in `runs.db`; add restore reference checks if needed. No new database file is added. |

## 3. Boundary decision

### 3.1 Options compared

| Option | Result |
| --- | --- |
| A. Store dated copies in `calendar.db` and edit them from the calendar | Rejected. It creates a second source of truth, duplicates lifecycle/permission rules, risks stale copies and violates the calendar design rule that operational overlays stay read-only. |
| B. Put milestone/target dates and approval deadlines into project settings JSON | Rejected. Settings JSON is a small preference map with no relational identity, status, due-date query, per-record ETag or clean migration path. It would also mix planning records with provider/model preferences. |
| C. Add minimal dated records in each owning module and read-only provider projections in the calendar | **Decision.** Ownership stays with the module that owns the lifecycle; the calendar keeps one provider contract and no copied data. |
| D. Add a new reporting schedule store or scheduler in this spike | Rejected. #1130 decides the reporting trigger boundary; #1147 implements the rule action on existing Operations triggers. This design only defines the read projection contract for #1152. |
| E. Add server-side reminder delivery or auto-expiry for deadlines | Rejected for this slice. The platform calendar design already defers server-side reminders; deadline metadata must not change approval or workflow behavior. |

### 3.2 Decision: owner records plus read models

**Decision D1:** each dated record stays in its owning module's database and API:

- Project milestones and deliverable target dates: `runs.db`, project/Conductor
  tables and `/api/projects/{projectId}/...` routes.
- Workflow approval deadlines: `runs.db`, `approval_rounds` beside
  `approvals`, and run/project approval read views.
- Report schedule occurrences: the schedule/trigger records chosen by #1130 and
  implemented by #1147; #1152 exposes a read model in the owner. No calendar
  table and no new schedule table are added by #1131.

**Decision D2:** the calendar touches these records only through owner read
services or read contracts. It never reads another module's SQLite file
directly. A source failure returns the existing `CalendarProviderOutcome`
`Denied`, `Unavailable` or truncated status, not a fabricated entry.

**Decision D3:** the calendar range and source caps remain unchanged:
`CalendarEntryLimits.MaxRangeDays` (93 days), `MaxEntriesPerSource` (2000),
`MaxPageLimit` (500) and `CalendarEntriesService` provider timeout/partial
status behavior. The new providers sort into the same combined query.

## 4. Record contracts and migrations

### 4.1 Project milestones

Owner: `StoryForge.Conductor/Projects` and `StoryForge.Core/Projects`, exposed
by `StoryForge.App/Web/Projects`.

**Proposed table `project_milestones`** in `runs.db`, created idempotently by
`ProjectStore.Initialize`:

| Column | Type and rule |
| --- | --- |
| `milestone_id` | `TEXT PRIMARY KEY`; new opaque id `ms_<guid>` (`ProjectIds` style). |
| `project_id` | `TEXT NOT NULL`; references an existing project in the same database. |
| `title` | `TEXT NOT NULL`; trimmed, 1–200 printable characters, no control characters. |
| `description` | `TEXT NULL`; optional plain text, at most 1000 characters; never shown in calendar overlays. |
| `due_date` | `TEXT NOT NULL`; strict `YYYY-MM-DD` date in the stored IANA zone. |
| `time_zone` | `TEXT NOT NULL`; validated IANA name via `PlatformTimeZones.RequireIana`, at most 64 characters. |
| `status` | `TEXT NOT NULL CHECK (status IN ('open', 'completed', 'cancelled'))`. |
| `completed_at` | `TEXT NULL`; UTC timestamp set when status becomes `completed`; cleared only if a future approved change allows reopening. |
| `version` | `INTEGER NOT NULL DEFAULT 1 CHECK (version > 0)`; incremented on each mutation. |
| `created_at`, `updated_at` | `TEXT NOT NULL`; UTC ISO-8601 timestamps. |

Add index `project_milestones_project_due` on
`(project_id, status, due_date, milestone_id)` for bounded owner reads.

**Semantics:**

- A milestone is a single all-day target date, not a time-of-day or a range.
- `timeZone` may be omitted in a request; the server resolves and stores the
  organization default time zone at write time (falling back to `UTC` only when
  no organization zone exists). The stored zone is returned and is authoritative
  for later all-day meaning. Changing the organization default does not move an
  existing milestone date.
- `due_date` is accepted only when it is a real calendar date; invalid dates or
  a Windows zone id return `400`.
- `status` transitions: `open` to `completed` or `cancelled` sets
  `completed_at` for `completed`; `completed` and `cancelled` are terminal for
  this slice. Deleting a milestone removes only that record; it does not change
  the project.
- A project archive keeps milestone rows in place. Owner reads may still return
  them with the project; new writes reject an archived project with `409`.
  Calendar overlays omit milestones of archived projects.

**Proposed project API:**

| Route | Use |
| --- | --- |
| `GET /api/projects/{projectId}/milestones` | Bounded list ordered by `due_date, milestone_id`; returns project-scoped milestones with `dueDate`, `timeZone`, `status`, `completedAt`, `version`. |
| `POST /api/projects/{projectId}/milestones` | Create an open milestone. Requires `project.update`, `Idempotency-Key` and an active project; returns `201`, `ETag` and audit. |
| `PATCH /api/projects/{projectId}/milestones/{milestoneId}` | Update title, description, due date, time zone or status. Requires `project.update`, `If-Match`, `Idempotency-Key`; increments `version` and returns a new `ETag`. |
| `DELETE /api/projects/{projectId}/milestones/{milestoneId}` | Delete a milestone. Requires `project.update`, `If-Match` and `Idempotency-Key`. |

Unknown, cross-organization or inaccessible project/milestone ids return `404`.
Stale `If-Match` returns `412`; the client reloads the owner record before
retrying. Missing `Idempotency-Key` on a write returns `400`. A write on an
archived project returns `409`.

**Audit:** add `project.milestone.created`, `project.milestone.updated` and
`project.milestone.deleted` under the existing `projects` category, using
mandatory audit with safe metadata (`projectId`, `milestoneId`, `status`,
`hasDueDate`, `version`, changed field names). Do not put description text in
audit metadata. Record with rollback of the previous row, matching
`ProjectEndpoints` audit rollback behavior.

**Owner UI:** add a `Milestones` section to the project page with anchor
`#project-milestones`: list, create form, edit/status controls and delete
confirmation. Show `Due` date and IANA zone; hide write controls without
`project.update` or on an archived project. Add the section to
`SectionNav` and keep the existing project sections unchanged.

**Calendar projection:** source type `project_milestone`; source id
`milestone_id`; source project id; title = milestone title; status = `open`
becomes `overdue` when `due_date` is before today in the entry's `timeZone` at
`asOf`, otherwise `scheduled`; `completed`/`cancelled` are omitted from the grid.
Deep link `/projects/{projectId}#project-milestones`; allowed actions `[open]`
plus `edit_in_owner` when the caller has `project.update` and the project is
active. Never include description or free-text notes.

### 4.2 Project deliverable target dates

Owner: same project/Conductor module, because deliverables are project outputs
and project archives already own the artifact/run rows.

**Decision D4:** a target date attaches to an existing declared deliverable
identity, not to an artifact version and not to a new deliverable entity. The
existing derived deliverable view remains the authority for whether a
deliverable exists and what artifact version satisfies it.

**Proposed table `project_deliverable_targets`** in `runs.db`:

| Column | Type and rule |
| --- | --- |
| `deliverable_target_id` | `TEXT PRIMARY KEY`; new opaque id `pdt_<guid>`. |
| `project_id` | `TEXT NOT NULL`. |
| `workflow_id` | `TEXT NOT NULL`; workflow id of the declared output. |
| `workflow_version` | `TEXT NOT NULL`; exact version whose output is targeted. |
| `output_name` | `TEXT NOT NULL`; declared final output name. |
| `target_date` | `TEXT NOT NULL`; strict `YYYY-MM-DD`. |
| `time_zone` | `TEXT NOT NULL`; validated IANA zone. |
| `version` | `INTEGER NOT NULL DEFAULT 1 CHECK (version > 0)`. |
| `created_at`, `updated_at` | `TEXT NOT NULL`; UTC timestamps. |

Add a unique index on `(project_id, workflow_id, workflow_version, output_name)`
and an index on `(project_id, target_date, deliverable_target_id)`. The unique
index allows one target date per declared output per project; the target is
updated or deleted rather than duplicated.

**Validation:**

- Creating/updating a target requires an active project in the caller's active
  organization.
- `workflowId`, `workflowVersion` and `outputName` must resolve in the host
  workflow catalog/service to a declared final output for that exact version,
  using the same published/visible catalog lookup as project deliverables.
  Unknown workflow version or output returns `400`; no target row is created.
- `outputName` is a stable identifier, not free text; `targetDate` and `timeZone`
  follow the same date/IANA rules as milestones.
- A target is optional. Clearing it deletes the target row; the derived
  deliverable remains visible without a date.
- Target rows do not store artifact version, status or completion. If the
  workflow package is later removed from the visible catalog, the owner read
  model reports the target as `unavailable` rather than deleting it or
  inventing a replacement date.

**Proposed project API:**

| Route | Use |
| --- | --- |
| `GET /api/projects/{projectId}/deliverable-targets` | Return target records for the project, ordered by `target_date, deliverable_target_id`. |
| `POST /api/projects/{projectId}/deliverable-targets` | Set a target for one `(workflowId, workflowVersion, outputName)`. Requires `project.update`, `Idempotency-Key`, active project; duplicate identity returns `409`. |
| `PATCH /api/projects/{projectId}/deliverable-targets/{targetId}` | Change `targetDate` or `timeZone`. Requires `project.update`, `If-Match`, `Idempotency-Key`; increments version. |
| `DELETE /api/projects/{projectId}/deliverable-targets/{targetId}` | Clear a target. Requires `project.update`, `If-Match`, `Idempotency-Key`. |

Reuse the same `404` cross-organization rule, `412` stale ETag rule, `409`
archived-project rule and `400` missing idempotency rule as milestones.

**Audit:** add `project.deliverable_target.set` and
`project.deliverable_target.cleared` under `projects`, with safe metadata
(`projectId`, `deliverableTargetId`, `workflowId`, `workflowVersion`,
`outputName`, `hasTargetDate`, `version`) and previous-row rollback.

**Owner UI:** extend the existing Deliverables section at
`#project-deliverables` with one optional target-date control per declared
deliverable row (date input, IANA zone field defaulted from the response/server,
clear action). This keeps deliverable identity in the existing derived view.
Show `Due` date; hide write controls without `project.update` or on archived
projects. No separate deliverable create form is added.

**Calendar projection:** source type `project_deliverable`; source id
`deliverable_target_id`; source project id; title = declared output name (or
`outputName` when the package is unavailable); status computed by the owner read
model at `asOf`:

- `produced` when the latest validated project artifact version for the declared
  output exists (same resolution as `project.deliverable`);
- `overdue` when not produced and `target_date` is before today in the stored
  `timeZone`;
- `scheduled` otherwise;
- `unavailable` when the exact workflow package/output cannot be resolved.

Deep link `/projects/{projectId}#project-deliverables`; allowed actions `[open]`
plus `edit_in_owner` only when the project is active and the caller has
`project.update`. The overlay does not include artifact hashes, artifact
versions, run ids or artifact content. Missing target dates produce no entry.

### 4.3 Workflow approval deadlines

Owner: `StoryForge.Conductor/Workflows/Runs`, with package configuration in
`StoryForge.Core/Workflows` and views in `StoryForge.App/Web/Workflows`.

**Step configuration decision D5:** add two optional `human.approval` `1.0.0`
configuration fields:

| Field | Type and rule |
| --- | --- |
| `dueInSeconds` | Optional integer, 60–2,592,000 (30 days). It is relative to the instant the approval gate opens, so workflow packages stay portable and contain no absolute dates. |
| `dueTimeZone` | Optional IANA time zone name, validated with `PlatformTimeZones.RequireIana`; used for display/overdue day semantics. If absent, the host resolves the project's organization default zone at gate open time, falling back to `UTC`. |

Add both fields to `WorkflowStepTypes.cs` and validate them in
`WorkflowStepValidator.ValidateConfiguration` using the existing range/type
mechanism plus an IANA check for `dueTimeZone`. Existing packages that omit both
fields remain valid and get no deadline. There is no new `human.approval`
version and no package runtime handler change.

**Proposed table `approval_rounds`** in `runs.db`, created idempotently by
`WorkflowRunStore.Initialize`:

| Column | Type and rule |
| --- | --- |
| `approval_round_id` | `TEXT PRIMARY KEY`; new opaque id `apr_<guid>`. |
| `run_id` | `TEXT NOT NULL`; existing run id. |
| `step_id` | `TEXT NOT NULL`; approval step id in the pinned package. |
| `round` | `INTEGER NOT NULL CHECK (round > 0)`; matches the next round number in `approvals`. |
| `opened_at` | `TEXT NOT NULL`; UTC instant when the run entered `waiting_for_approval` for this round. |
| `due_at` | `TEXT NULL`; UTC instant when `dueInSeconds` is configured; null otherwise. |
| `time_zone` | `TEXT NULL`; IANA display zone when `due_at` is non-null. |
| `closed_at` | `TEXT NULL`; UTC instant when a decision closes this round. |

Add unique index `approval_rounds_run_step_round` on
`(run_id, step_id, round)` and index
`approval_rounds_open_due` on `(closed_at, due_at, run_id)`.

**Lifecycle:**

1. When `WorkflowRunService` transitions a run to `waiting_for_approval`, it
   inserts an `approval_rounds` row for the next round in the same transaction
   as the run transition and `run.waiting_for_approval` event. If `dueInSeconds`
   is configured, `due_at = opened_at + dueInSeconds` and `time_zone` is the
   validated configured zone or resolved organization zone. If not configured,
   the row still records `opened_at` and has null due fields.
2. When `RecordApproval` commits a decision, the same transaction sets
   `closed_at` on the matching open round.
3. A `changes_requested` decision re-opens the gate on a later round; the new
   round gets a new row and a fresh relative deadline. The old round keeps its
   original deadline and closed time.
4. Existing runs, old approvals, archived run snapshots and old project archives
   have no `approval_rounds` rows. They remain readable and leave due fields
   null. No migration fabricates a deadline from `updated_at` or waiting age.
5. Due dates are metadata only. A past deadline never blocks a decision, never
   auto-rejects, never changes run status and never triggers a background job.

**API and UI metadata:**

- Extend `WorkflowRunStore.ListPendingApprovals` to return the open round's
  `approval_round_id`, `opened_at`, `due_at` and `time_zone`; keep the existing
  `WaitingSince` fallback for rows without an open round.
- Extend `ProjectPendingApprovalRecord` and `ProjectApprovalDto` with optional
  due fields (`approvalRoundId`, `dueAt`, `timeZone`, `isOverdue`) while keeping
  `AgeSeconds`, `RunLink` and the existing fields unchanged. `isOverdue` is
  computed on the server as `status is waiting and dueAt < now`; clients do not
  infer it from the browser clock.
- Extend `WorkflowRunDetailDto` with optional pending due fields and a
  server-computed overdue flag. Add optional due metadata to
  `WorkflowApprovalDto` from the joined round so decision history can show the
  deadline that applied, without changing decision rows.
- Update `RunPage` pending approval UI and the project Approvals list to show
  the deadline, zone and `Overdue` badge when set. Update the workflow builder
  approval step configuration only as far as the existing config-field editor
  supports the two optional fields; package validation remains authoritative.
- Do not add a decision endpoint, a due-date edit endpoint, a bulk expiry
  action or a new notification route.

**Decision D6:** approval decisions remain human/approval-review only. The
existing `POST /api/runs/{runId}/steps/{stepId}/decision` route keeps its
`approval.review` permission and `approve` scope gate, agent-linked identities
remain denied by `RbacService.DeniesAgentApproval`, and the existing
`run.decision.recorded` audit remains unchanged. Nothing in #1151 adds a
service-identity or agent approval path or changes decision behavior.

**Calendar projection:** source type `approval_deadline`; source id
`approval_round_id`; source project id (the run's project); title uses safe
workflow/step identifiers (for example `Approval needed: {workflowId}
{workflowVersion} · {stepId}`); `startAt = endAt = due_at` UTC,
`pointInTime = true`, `allDay = false`, `timeZone = stored zone`; status
`overdue` when open and `due_at < asOf`, otherwise `pending`. Only runs in
accessible active projects with an open round and non-null `due_at` are
projected; runs without a project or without a deadline are omitted. Deep link
`/runs/{runId}#step-{stepId}`; allowed actions `[open]` only. The overlay never
contains the prompt, inputs, approval note or free text.

### 4.4 Report schedule occurrences

**Decision D7:** **`StoryForge.Operations` owns report schedules** through the
#1130/#1147 rule action and time trigger (`RuleTimeSchedules`);
`StoryForge.Reporting` owns report definitions and generation only. #1131 and
#1152 add no report schedule table, recurrence engine or scheduler. #1152 adds
the read-only port `IOperationsReportScheduleReader` in `StoryForge.Operations`,
implemented by `OperationsStore.ListReportScheduleOccurrences`, and reuses the
Operations schedule calculation and trigger states. #1152 adds no public HTTP
route, controller or UI. #1153's `CalendarReportScheduleEntryProvider` calls
the port server-side, so the existing `GET /api/calendar/entries` route is the
only client route. The contract below is binding on #1152:

- A schedule is a non-relative Operations time trigger (`fixed`, `interval` or
  weekly days/local time/IANA zone) whose enabled rule version includes the
  #1147 report-generation action. Relative triggers (`RuleTimeSchedules.IsRelative`)
  need an external anchor and event triggers need an event, so neither is
  projected as a report schedule occurrence.
- The owner read query accepts `organizationId`, optional `projectId`,
  required `from`/`to` UTC instants (bounded to the calendar's 93-day maximum),
  optional `asOf`, and a bounded limit. It returns only schedule occurrences in
  the half-open range `[from, to)`.
- Each occurrence returns: `occurrenceKey` (canonical UTC scheduled instant),
  `ruleId`, `triggerId`, `reportKey`, `definitionVersion`, `templateKey`,
  `templateVersion`, `format`, `scopeKind`, optional `projectId`, `scheduledFor`,
  `timeZone`, trigger `status`, `deepLink`, optional `sourceVersion` and
  `canEditInOwner`. `triggerId` is the source id.
- The owner computes occurrences in the range using the same schedule math as
  firing: `RuleTimeSchedules` starts from the trigger's current slot or
  `next_due_at`, then advances only forward within the range with a hard
  per-schedule and per-response bound. No calendar code calculates recurrence.
- Only rules with status `enabled` and triggers with status `scheduled` or `due`
  produce occurrences. Trigger statuses `disabled`, `failed`, `cancelled`,
  `running` and `succeeded` produce no future grid entries. Historical
  `trigger_fires` are not calendar occurrences; a currently running recurring
  trigger shows its next slot only after the run completes and `next_due_at` is
  set again.
- The occurrence title uses the report definition title only when the caller
  can read it; otherwise use safe identifiers (`reportKey` and definition
  version). Never include report parameters, saved-query values, file names or
  generated content.
- Permissions are rechecked by the owner read query: the caller needs
  `reporting.read` on the organization, `operations.rules.read` for the
  Operations schedule, and `project.read`/project visibility for a
  project-scoped report. A caller without these permissions gets no entries
  from that source; the calendar reports `forbidden` or omits the source using
  its existing provider status rules, never a title/count leak.
- The owner returns `deepLink` as `/operations/rules?trigger={triggerId}`
  (existing owner UI). The calendar never composes owner routes for new
  sources.
- `canEditInOwner` is true only when the caller has human-only
  `operations.rules.manage`. Calendar actions remain `[open]` (plus
  `edit_in_owner` only when the owner reports `canEditInOwner`); the calendar
  never enables, runs, cancels or edits a schedule.
- Operations retains its own retention and audit; #1152 stores nothing in
  `calendar.db` and emits no new audit event for a read. No schema migration is
  added by #1152 beyond #1147.

**Calendar projection:** source type `report_schedule`; source id = `triggerId`;
entry id includes occurrence key;
`startAt = endAt = scheduledFor` UTC, `pointInTime = true`, `allDay = false`,
`timeZone` from the schedule definition; status from the owner trigger
(`scheduled` or `due`); category `report_schedule`; deep link from the owner;
allowed actions from the owner. If no schedule occurs in the requested range,
the provider returns an empty list and `ok`/permitted source status.

## 5. Unified calendar contract changes

### 5.1 Entry types and sources

Add the following proposed values to `CalendarEntryTypes`:

| Entry type | Owner | Source id | Read permission beyond `calendar.read` |
| --- | --- | --- | --- |
| `project_milestone` | Projects/Conductor | `milestone_id` | `project.read` for the project |
| `project_deliverable` | Projects/Conductor | `deliverable_target_id` | `project.read` for the project |
| `approval_deadline` | Workflows/Conductor | `approval_round_id` | `project.read` for the run's project |
| `report_schedule` | Operations (#1152) | `triggerId` | `reporting.read`, `operations.rules.read` and project visibility (§4.4) |

Add them to `CalendarEntryTypes.All`, `CalendarEntriesQueryParser` source
validation, `ui/src/api/calendarApi.types.ts` `CalendarSourceType`, and
`ALL_SOURCE_TYPES` in `ui/src/lib/calendarDates.ts`. Existing source values and
defaults stay valid. Unknown sources still return `400`.

### 5.2 Envelope mapping

| Entry type | `allDay` / dates | `startAt` / `endAt` | Status | Deep link | Allowed actions |
| --- | --- | --- | --- | --- | --- |
| `project_milestone` | `allDay = true`, `startDate = due_date`, `endDateExclusive = due_date + 1` in stored zone | null | `scheduled` or `overdue` (open only) | `/projects/{projectId}#project-milestones` | `open`; `edit_in_owner` with `project.update` and active project |
| `project_deliverable` | `allDay = true`, one local day | null | `scheduled`, `produced`, `overdue` or `unavailable` | `/projects/{projectId}#project-deliverables` | `open`; `edit_in_owner` with `project.update` and active project |
| `approval_deadline` | `allDay = false` | equal UTC `due_at` | `pending` or `overdue` | `/runs/{runId}#step-{stepId}` | `open` only |
| `report_schedule` | `allDay = false` | equal UTC `scheduledFor` | owner `scheduled` or `due` | `/operations/rules?trigger={triggerId}` | `open`; `edit_in_owner` only with `operations.rules.manage` |

Date-only entries use the existing all-day fields so the calendar UI renders
them on the correct local day, including DST boundaries. Their local-day
membership is checked by resolving `due_date` at local midnight and the next
date at local midnight with `PlatformTimeZones.ResolveLocal`; a date entry is
included when that local day overlaps `[from, to)`. Timed entries use direct UTC
instant comparison. Each entry sets `visibility = "details"`,
`EditableInCalendar = false` and `SourceVersion` when the owner exposes a
version. Source references include `sourceType`, `sourceId` and `projectId` when
applicable; the existing source object shape is reused without adding copied
owner data.

**Server-computed status:** project/approval overdue state uses the query
`asOf` and the stored zone/instant. Do not use browser local time or the host
operating-system zone. `CalendarEntriesService` keeps its existing partial
result and source-status behavior; a failed or forbidden owner source does not
erase other sources.

### 5.3 Provider registration and owner reads

Proposed new host file `dotnet/src/StoryForge.App/Web/Calendar/CalendarDatedRecordProviders.cs`
with:

- `CalendarProjectMilestoneEntryProvider`
- `CalendarProjectDeliverableEntryProvider`
- `CalendarApprovalDeadlineEntryProvider`
- `CalendarReportScheduleEntryProvider` (added by #1153 after #1152's read
  contract exists)

Each provider implements `ICalendarEntryProvider`, checks `calendar.read` at
the route and its owner read permission/provider visibility, filters by
organization, active project/state and the `projectId` query filter, calls the
owner read model/service, and returns `CalendarProviderOutcome` with bounded
entries. No provider opens `runs.db`, `reporting.db` or `operations.db` directly
from the calendar module; host services expose the needed read methods.

Register the providers in `CalendarEntriesEndpoint.Map` beside the existing
native and Operations providers. Update `CalendarEntryActions.Vocabulary` only
if a new action name is truly needed; this design uses existing `open` and
`edit_in_owner`. Tests in `CalendarEntriesApiTests` and
`CalendarEntriesServiceTests` must cover closed source validation, action
vocabulary, permissions, bounds, partial failure and no calendar.db writes.

### 5.4 Calendar UI

- Add source labels and filter options in
  `ui/src/pages/calendar/calendarDisplay.ts`:
  `Project milestones` (`project.read`), `Deliverable targets`
  (`project.read`), `Approval deadlines` (`project.read`) and
  `Report schedules` (`reporting.read`). Options appear only when the session
  has the relevant permission, matching the existing operational-source
  pattern.
- Add status labels `produced` and `unavailable` if not already covered;
  existing `overdue`, `pending`, `scheduled` labels are reused.
- Generalize action labels by entry type (`open` shows "Open project", "Open
  run", "Open schedule" or the existing "Open in Operations" as appropriate;
  `edit_in_owner` shows "Edit in project" for project entries). The detail
  panel keeps `editableInCalendar=false`, renders the owner deep link and never
  opens a second edit form for operational entries.
- Add UI tests for labels, permission-hidden source options, read-only detail
  panel and deep links. Add browser E2E for the new overlay entries and partial
  source status in #1153.

## 6. Permissions, audit and security

### 6.1 Authorization matrix

| Operation | Scope and permission | Rules |
| --- | --- | --- |
| List/read project milestones and deliverable targets | `RbacScopeKind.Project`, `project.read` | Existing project visibility and organization isolation; archived project rows are readable in the owner module. |
| Create/update/delete milestone or target | `RbacScopeKind.Project`, `project.update` | Existing project route authorization and `RequiredScope` behavior; no new role. Agent-scoped credentials lack `ProjectUpdate` in `RbacCatalog.BuildScopePermissions`, so agents do not gain a write path. `If-Match` and `Idempotency-Key` on writes; archived project writes return `409`. |
| Set approval config | Existing workflow package validation/publish authorization and `workflow.write` route policy | Package validation rejects bad values; existing package version/publish flow unchanged. |
| Read pending approval due metadata | Existing run/project approval routes (`project.read`) | No new permission; server computes `isOverdue` from `asOf`/now. |
| Decide approval | Existing `approval.review` and `approve` scope on `/api/runs/{runId}/steps/{stepId}/decision` | Unchanged; agent-linked identities stay denied; no new approval action or path. |
| Report schedule occurrence query (#1152) | `reporting.read` plus project visibility and approved #1130 owner read permission | Owner rechecks permissions; no entry or title/count leak when denied. |
| Calendar entries query | `calendar.read` (human-only route) plus each provider's read permission | Existing `CalendarEntriesService` source status rules; `projectId` filter never grants project access. |

All new routes must be registered in `RbacAuthorization.cs` (project routes or
reporting/Operations owner policy) before handlers exist; unregistered routes
stay denied by default. Cross-organization ids return `404`; inaccessible
project ids return `404` at the calendar query boundary and are omitted from
overlays. Never use `calendar.write` or `calendar.manage` to edit an owner
record.

### 6.2 Audit

- Project milestone and deliverable target writes: mandatory audit under
  `projects`, with rollback of previous rows on failure, as described in §4.
- Existing project audit (`project.created`, `project.updated`,
  `project.archived`, `project.restored`) keeps its shape; new events are
  additive.
- Approval deadline configuration is part of package validation/publish and
  uses existing workflow audit; no new runtime audit is written for a read or a
  due-date evaluation. Approval decisions keep `run.decision.recorded` under
  `workflows`.
- Report schedule occurrence queries are read-only and write no calendar or
  schedule audit. The schedule owner retains any audit defined by #1130/#1147.
- Audit metadata contains ids, versions, statuses, dates, zone names and safe
  error/reason codes only. No descriptions, prompts, notes, report parameters or
  artifact content.

### 6.3 Privacy and data minimization

- Calendar overlay titles come from safe owner fields: milestone title,
  deliverable output name (or workflow identifier), workflow/step identifiers
  and report title/key. Descriptions, notes, prompts, inputs, report parameters,
  file names and content stay behind the owner deep link.
- `calendar.db` gains no tables, no schedule copy and no foreign-key dependency
  on `runs.db`, `reporting.db` or `operations.db`. Backups and restore keep
  each module's own data lifecycle.
- Source status for a denied provider reports only the generic `forbidden`
  status and reason code; it does not reveal whether hidden records exist.

## 7. Notification and reminder decision

**Decision D8:** all four dated sources are display-only in this slice.

- Project milestones and deliverable target dates have no email, push or
  in-app reminder. Overdue is a computed calendar/owner view state, not a
  notification or escalation.
- Approval deadlines do not notify anyone, do not auto-reject or auto-cancel a
  run and do not change the approval decision endpoint. `isOverdue` and
  `Overdue` badge are metadata only.
- Report schedules execute through the #1147 owner trigger worker, not through
  the calendar. Calendar entries show scheduled occurrences only; no external
  delivery or reminder is implied.
- No new scheduler is added. If a later approved issue adds reminders, it must
  define its own scheduler/preferences/channels/audit and may reuse Operations
  time triggers and an owner action; it must not be added as hidden side effects
  of calendar reads.

## 8. Retention, backup, compatibility and limits

### 8.1 Retention and lifecycle

- Project milestones and deliverable targets remain with the project. Archiving
  a project keeps the rows; it hides them from calendar overlays and blocks new
  writes. Deleting a single milestone/target is a hard delete of that row with
  audit. No background cleanup runs on them.
- `approval_rounds` rows remain with their run; they are not a new retention
  class. Closed rounds are small (ids, timestamps, zone) and may be pruned only
  when the owning run retention policy deletes the run. Existing runs/archives
  without rounds remain valid.
- Report schedule occurrences are computed reads; the owner's schedule and
  trigger retention is defined by #1130/#1147. The calendar stores nothing to
  retain.

### 8.2 Backup and restore

- Add `project_milestones` and `project_deliverable_targets` to
  `ProjectBackup.ProjectTables` with `project_id = $id` scopes; add
  `approval_rounds` with
  `run_id IN (SELECT run_id FROM main.runs WHERE project_id = $id)`.
- `ProjectBackup` already skips a table absent from an older database on export
  and creates an absent table from an archive on import. Keep the project
  archive format name/version at `storyforge-project` v1: additive tables are
  ignored by an older host and missing tables in an older archive leave the new
  tables empty on a new host.
- `runs.db` is already in `FullInstanceBackupService.SnapshotDatabases`. Add
  restore checks for `project_milestones`/`project_deliverable_targets` project
  ownership and `approval_rounds` run ownership when those tables exist,
  following the existing conditional `TableExists` checks in
  `FullInstanceBackupService.Restore.cs`.
- Tests for both backup paths must cover old database/archive upgrade, new
  archive restore, project overwrite restore, and cross-organization denial.

### 8.3 Validation and bounds

- Dates: strict `YYYY-MM-DD` real dates within 1900-01-01–2100-12-31; no
  timezone-less timestamps for date-only records.
- Timestamps: UTC ISO-8601 stored internally; API returns offsets/UTC as
  existing owner APIs do; intervals use UTC.
- IANA zones: `PlatformTimeZones.RequireIana`, max 64 characters; no Windows
  zone ids, host zone fallback or fixed offsets in stored values.
- Limits: milestone title 1–200 chars, description 0–1000 chars; up to 500
  milestones and 500 deliverable targets per project; `dueInSeconds`
  60–2,592,000; schedule occurrence query obeys the calendar 93-day range,
  2000 entries per source and 500 page limit; owner occurrence query has a
  bounded per-schedule and per-response count. Over-limit list queries return
  bounded/truncated responses rather than unbounded scans.
- Error responses use the existing problem/validation shapes and never echo
  sensitive content.

### 8.4 Non-goals and reopen conditions

Non-goals for #1150–#1153:

- no milestone time-of-day, multi-day range, recurrence or dependency graph;
- no new deliverable definition, completion status, approval or artifact
  lifecycle in the target table;
- no absolute approval dates inside portable workflow packages and no automatic
  approval expiry/escalation;
- no report schedule store, recurrence engine, scheduler or delivery channel in
  #1131/#1152/#1153;
- no calendar-side edits, reminders or notifications for operational overlays;
- no inference of dates from timestamps, run age, artifact creation or report
  generation history;
- no external calendar synchronization of these overlays.

Reopen this record if any of these becomes required: editing milestones inside
the calendar, server-side reminders/delivery, multi-day or recurring
milestones, explicit deliverable owner records, auto-expiring approvals, or a
report schedule representation outside the #1130/#1147 owner. Each requires a
new decision and security/privacy review.

## 9. Acceptance mapping for #1131

| Acceptance criterion | Where addressed |
| --- | --- |
| Design record maps each proposed dated record to its owning module and API, with schema/migration impact and compatibility notes. | §2 evidence; §4.1–§4.4 ownership, tables, routes and compatibility; §8.2–§8.3 backup/validation; §10 child mapping. |
| Calendar overlays remain read-only and source-of-truth ownership is preserved. | §3 boundary decision; §5.2 envelope; §5.3 providers; §6.1 permissions; §8.4 non-goals. |
| Security, permission, audit, timezone and retention decisions are recorded. | §4 record semantics; §5.2 status/time zone; §6 permissions/audit/privacy; §7 notifications; §8 retention/backup/limits. |
| Follow-up implementation issues are split by owning module; no implementation in the spike. | §10 maps #1150–#1153 with dependencies and scope amendments; this file contains design only. |

## 10. Mapping to child implementation issues

| Issue | Scope in this design | Dependencies and scope amendment |
| --- | --- | --- |
| **#1150 Project milestone and deliverable target dates** | Add `project_milestones` and `project_deliverable_targets` tables, migrations, validation, ETag/idempotency writes, project APIs, milestone owner UI, deliverable target controls in the existing deliverables view, audit, backup and tests in `StoryForge.Core/Projects`, `StoryForge.Conductor/Projects`, `StoryForge.App/Web/Projects` and the project UI. | Scope amendment: date-only all-day records with explicit IANA zone; deliverable targets attach to existing declared workflow outputs and do not create a deliverable entity; no reminder scheduler. Must not write `calendar.db`. |
| **#1151 Workflow approval due dates and overdue metadata** | Add optional `dueInSeconds`/`dueTimeZone` config to `human.approval@1.0.0`, validation, `approval_rounds` table and lifecycle in `WorkflowRunStore`/`WorkflowRunService`, pending/history DTOs, `ProjectApi.Approvals`, run/project approval UI, overdue metadata, backup and tests. | Scope amendment: relative deadline materialized per round; metadata only; no auto-reject, no notification scheduler, no decision route or permission change. Keep agent-linked approval denial and existing `approval.review`/`approve` behavior. |
| **#1152 Report schedule occurrences for calendar read-only overlays** | Add read-only port `IOperationsReportScheduleReader` and `OperationsStore.ListReportScheduleOccurrences` in `StoryForge.Operations`; project bounded occurrences from #1147 report action plus non-relative Operations time triggers using `RuleTimeSchedules`; return report/template versions, occurrences, zone, status, safe title, deep link `/operations/rules?trigger={triggerId}` and `canEditInOwner`; tests for states, permissions and cross-organization denial. No HTTP route in #1152; #1153 uses the port through existing `GET /api/calendar/entries`. | Depends on #1130 design and #1147 schedule action. Scope amendment: Operations owns the schedule; no new schedule store, no calendar recurrence engine, no `calendar.db` copy, no public route; owner rechecks `reporting.read`, `operations.rules.read` and project visibility; only enabled rules with trigger status `scheduled` or `due` project occurrences; fixed/interval/weekly only. |
| **#1153 Calendar read-only overlay providers for milestones, approval deadlines and scheduled deliverables** | Add `project_milestone`, `project_deliverable`, `approval_deadline` and `report_schedule` entry types, query source validation, permission-checked `ICalendarEntryProvider`s, source/status/action labels, detail panel links, provider tests and browser E2E, calendar verification/operator docs. | Depends on #1150, #1151 and #1152. Scope amendment: providers call owner read models only; no writes from calendar; date-only entries map to all-day dates, approval/report occurrences map to UTC point entries; `EditableInCalendar=false`; existing non-overlay behavior unchanged. |

As with #1129, child issues stay blocked until this record is approved. After
approval, the scope amendments above should be recorded in the child issue
bodies and the child issues should link this record.
