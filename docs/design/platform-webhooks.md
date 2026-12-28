# Platform webhooks

Status: approved design record for issue #1129, approved on 2026-12-27 in
[#1129](https://github.com/schbubba/StoryForge/issues/1129#issuecomment-8108916966),
written against `main` at `44ca992`. Child issues #1142–#1144 received the recorded
scope amendments. #1142–#1145 implementations are complete. See
[webhook operations](../webhooks.md) for the current outbound, inbound and UI
operator runbook.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the proposed choice for review. A later approval decides it.

Related documents: [target architecture](architecture.md),
[business operations layer](business-operations-layer.md),
[business operations Phase 0 decisions](archive/business-operations-phase0-decisions.md),
[organization and RBAC](organization-rbac.md),
[protected workflows](protected-workflows.md),
[security audit](security-audit.md),
[security overview](../security-overview.md),
[backlog index](../backlog/README.md), and
[documentation index](../README.md).

## 1. Summary

**Goal:** one reusable platform webhook capability for two jobs:

1. **Outbound event subscriptions.** An organization or project subscribes to
   approved platform events and receives signed HTTPS `POST` deliveries with
   bounded retries, delivery history and managed secret rotation.
2. **Inbound workflow triggers.** A host-owned receiver endpoint authenticates
   signed external events and maps them into typed inputs of a published
   workflow. It starts runs through the existing host run boundary.

Workflow packages stay declarative. A package names inputs and steps; it never
contains a webhook route, signing secret, HTTP client or callback URL. No child
issue adds webhook code to a package.

The existing Operations integration feature stays the business-operations
integration surface. This design does not widen its closed adapter catalogue,
connection grants, mapping types or outbox operations. Operations remains able
to receive external events and dispatch its own actions exactly as it does now.

**Primary constraint:** the default install works without a paid service or an
external account. Outbound delivery goes to an optional customer-operated
receiver URL. Inbound receipt works on the local host; remote senders need an
operator-provided reverse proxy or network path with TLS. Live delivery to an
external receiver is external evidence, not a claim of this design or its
deterministic test suite.

## 2. Existing evidence

The design reuses the following code and records. Paths are relative to the
repository root.

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Operations inbound receiver | `OperationsEndpoints.Integrations.Inbound.cs` exposes public `POST /api/operations/integrations/inbound/{endpointId}`. `OperationsIntegrationService.ProcessInboundAsync` checks endpoint, connection, grant, adapter, dedupe, rate limit, vault secret and HMAC, then records a receipt, optional safe mapping and mandatory audit. | Reuse bounds and receipt/rejection semantics, the public-callback gate exception and audit discipline; apply the hardened check order in §7.3. Do not reuse the Operations tables or org-only connection/grant model. |
| Operations outbound adapters | `OperationsIntegrationAdapters.cs` verifies `X-StoryForge-Event-Id`, `X-StoryForge-Timestamp` and `X-StoryForge-Signature` with HMAC-SHA256 over `timestamp.body`. `WebhookIntegrationAdapter` signs outbound actions with `Idempotency-Key`, `X-StoryForge-Operation`, `X-StoryForge-Timestamp` and `X-StoryForge-Signature` (`sha256=<hex>`). | Reuse the signature construction and constant-time comparison through a shared host helper. Platform events add event-specific headers and a different envelope. |
| Public-address and egress policy | `WebhookDestinationPolicy.cs` rejects non-public literal and DNS addresses, re-checks every answer at dispatch, pins the connected public socket, refuses redirects and fails closed. `IntegrationValidation.IsPublicAddress` covers IPv4 and IPv6 special ranges. | Extract and reuse as the one host egress policy. Do not copy or weaken the IP ranges or DNS pinning. |
| Operations outboxes | `operations_outbox` carries run-start requests with a durable request key and lease retry. `integration_action_outbox` carries closed integration actions with deterministic idempotency, attempts, leases, retry delay and unknown-outcome exceptions. | Reuse the durable-outbox, lease, idempotency and unknown-outcome semantics. Platform webhook deliveries live in `webhooks.db` because the scope, history, permissions and lifecycle differ. |
| Managed vault for integration secrets | `IntegrationSecretReferences.cs` builds `vault://integrations/{organizationId}/{connectionId}`. `RuntimeIntegrationSecretResolver.cs` resolves it through admin-only runtime routes. Python `IntegrationSecretService` uses hashed vault entries and fails closed with no environment fallback. | Reuse the same vault, hashed-entry pattern and admin-only runtime-route pattern under a new `vault://webhooks/...` namespace. Do not add environment fallback or a second vault. |
| Audit trail | `AuditContract.cs` defines a closed category list; `OperationsAuditRecorder` and `OperationsIntegrationService` use preflight and mandatory background audit. Operations integration secrets are audited under `credentials`. | Add one `webhooks` category to the existing audit trail. Use `credentials` for secret changes. Reuse mandatory audit, rollback and redaction patterns. |
| RBAC and route gate | `RbacCatalog.cs` defines stable permissions; `operations.integrations.manage` is human-only and granted through the built-in roles. `RbacAuthorization.cs` requires a route policy for every API route. `AuthEndpoints.UseNetworkGate` and `RbacAccess.UseAuthorization` exempt the Operations inbound callback from session authentication. | Add one human-only `webhooks.manage` permission and explicit route policies. Add a narrow public exception for the new inbound callback, not a general `/api/webhooks` exception. |
| Workflow run start | `IHostRunStarter.cs` exposes `StartForActorAsync(actor, command, requestId)`. It rebuilds the actor identity, calls `WorkflowRunApi.StartAsync`, re-checks `workflow.execute` for the project, preserves request-key idempotency, snapshots the package and records `run.started` audit. `WorkflowRunApi.NormalizeRequestKey` accepts bounded safe identifiers up to 128 characters. | All inbound triggers start runs only through this boundary as a named service identity. No trigger writes to `runs.db` or calls `WorkflowRunStore` directly. |
| Run lifecycle observation | `WorkflowRunLifecycle.cs` defines `IWorkflowRunLifecycleObserver.RunTransitionCommitted`. `OperationsRunObserver` records or spools committed run transitions for Operations. | Add a platform run observer for the approved run event subset. Store event capture with idempotent event keys and a restricted spool for store outages, like the Operations observer. |
| Operations business events | `OperationsStore.Events.cs` appends safe immutable events with organization sequence and exposes `ListBusinessEventsPage` with an opaque sequence cursor. `BusinessEventTypes` is a closed registry. `BusinessEventPayloadValidator` bounds payloads to 4,096 bytes, depth 2, 24 keys, 16 array items and 256-character strings, and forbids free-text, personal and secret keys. | Relay an approved subset to platform subscribers through a host adapter that reads the event log with a durable cursor. Do not change Operations write paths or insert platform rows inside Operations transactions. |
| Separate module stores | `StoryForge.Operations`, `StoryForge.Calendar` and `StoryForge.Reporting` own separate SQLite databases. `FullInstanceBackupService` snapshots the host and runtime databases. Organization removal purges Operations and Calendar data in `RbacEndpoints.Lifecycle.cs`. `--reset-owner` purges organization data in `WebCommand.cs`. | Add `StoryForge.Webhooks` and `webhooks.db`. Include the new database in full-instance backup/restore, organization removal and owner reset. |

**Existing gaps this design fills:**

- No platform event catalogue, organization/project subscription model, event
  fan-out, delivery history or rotation API/UI.
- No direct inbound-to-workflow typed input mapping. Existing Operations inbound
  mapping is limited to `event.record` and `work_item.create` inside Operations.
- No webhook audit category or human-only webhook management permission.
- No retention, manual exception or history product for generic platform
  deliveries.

## 3. Boundary decision

### 3.1 Options compared

| Option | Shape | Assessment |
| --- | --- | --- |
| A. Extend the Operations integration core | Add project scope, generic events, workflow triggers and rotation to `operations.db`, `integration_connections`, grants, endpoints and `integration_action_outbox`. | **Reject.** It would widen Operations' closed adapter kinds, grant catalogue and mapping types. It would tie workflow triggers and project events to the Operations domain, make Operations UI and `operations.integrations.manage` serve two products, and make Operations organization purge and reset own unrelated platform subscriptions. The existing calendar design already rejects silently widening this closed catalogue. |
| B. New host-owned platform webhook module | Add `StoryForge.Webhooks` and `webhooks.db`; add host endpoints, workers and UI. Extract and reuse the Operations egress policy, HMAC helper, vault pattern, audit, run-start boundary and event-source patterns. | **Decision: choose this boundary.** It keeps one reusable platform capability, separate ownership and lifecycle, and still reuses the security-critical host pieces instead of copying them. Operations tables, routes, permissions and catalogue do not change. |
| C. Host relay only, backed by Operations outbox/connections | Store platform subscriptions as Operations connections/grants and enqueue platform deliveries into `integration_action_outbox`; add an adapter kind or operation for platform events. | **Reject.** Project scoping, event filters, history, retention, secret rotation and inbound typed workflow triggers do not fit the connection/grant/operation shape. Changing that shape risks the shipped Operations contract and still needs new platform tables and UI. |

### 3.2 Decision: host module with shared host boundaries

**Decision:** platform webhooks are a host-owned module, separate from
Operations and from every domain module.

- New library `dotnet/src/StoryForge.Webhooks` owns the domain records,
  validation, SQLite store and migrations for `webhooks.db`.
- New host layer `dotnet/src/StoryForge.App/Web/Webhooks` owns HTTP endpoints,
  management service, outbound dispatcher, inbound receiver, trigger worker,
  event capture, shared transport integration and UI-facing DTOs.
- `StoryForge.Webhooks` never reads another module's SQLite database. The host
  layer may call a module's public read service (for example
  `OperationsStore.ListBusinessEventsPage`) through a host adapter.
- Operations keeps its current tables and behaviour. Its `WebhookIntegrationAdapter`
  calls the extracted shared transport helper for destination policy, DNS
  pinning and HMAC helpers, with the same headers and tests. No Operations
  contract or migration changes are required by this design.
- Workflow packages contain no webhook code. They only declare typed inputs
  that an inbound trigger can map, and they name normal step types.

**Extracted shared host transport.** #1142 creates one shared host component
(name and file placement are implementation detail) that owns:

1. outbound `https` target validation, public-address checks, DNS re-resolution
   and socket pinning, redirect refusal and closed failure classes;
2. HMAC-SHA256 signing and constant-time verification helpers for the
   `timestamp.rawBody` form;
3. safe, bounded response handling (status only; no response body stored);
4. the public-address resolver seam used by deterministic tests.

Operations and platform webhooks call this component. This is the one egress
policy and signing helper in the host; platform delivery adds no second copy of
the IP-range lists or socket connector.

**Delivery queues.** Operations keeps its `integration_action_outbox` and
`OperationsIntegrationService` dispatch loop unchanged. Platform webhooks own
`webhook_deliveries` and a platform delivery worker in `webhooks.db`. These are
two durable queues because module ownership, scope, history and lifecycle
differ; they share the transport above and the same outbox safety contract
(lease, deterministic idempotency, bounded retry, unknown outcome and safe
audit). This refines the earlier #1143 sketch phrase "reuse the approved
Operations outbox ... instead of adding a parallel delivery system": platform
delivery does not write Operations tables and does not copy egress, signing or
SSRF code. #1143 is amended after approval to record this boundary.

**What stays module-owned.** Platform webhooks own:

- subscription and inbound endpoint records, event filters, project filters and
  target/receiver configuration;
- the platform event log, fan-out deliveries, delivery attempts/history,
  inbound receipts, trigger jobs and webhook delivery exceptions;
- platform retention cleanup and the `/api/webhooks` management API;
- platform webhook secret references, status and rotation orchestration;
- the `/webhooks` UI.

## 4. Architecture and storage

### 4.1 Components

```text
Domain event sources                    Platform webhook module
------------------------                -----------------------
WorkflowRunLifecycleObserver  ──┐
                                ├──▶  event capture / relay
OperationsStore business events ┘          │
                                           ▼
                                  webhooks.db: events + deliveries
                                           │ lease claim
                                           ▼
                                  outbound dispatcher
                                    ├── shared egress policy / DNS pin
                                    ├── vault resolve (admin runtime route)
                                    └── signed HTTPS POST
                                           │
                                  history / retry / unknown exception

External sender ── signed POST ──▶ /api/webhooks/inbound/{endpointId}
                                           │ verify, dedupe, rate/body caps
                                           ▼
                                  webhooks.db: receipt + trigger job
                                           │ lease claim
                                           ▼
                                  trigger worker
                                    └── HostRunStarter.StartForActorAsync
                                        (service identity, request key)
                                           │
                                           ▼
                                      workflow run
```

### 4.2 `webhooks.db` tables

The tables below are the design shape. Exact column types, indexes and additive
migration SQL belong to #1142 (subscriptions and inbound endpoints), #1143
(events, deliveries, exceptions and cursors) and #1144 (receipts and triggers).
Every table is organization-scoped, and project
columns are nullable only where the record is organization-wide. All times are
stored in UTC and exposed in ISO 8601 UTC form.

| Table | Purpose and key fields |
| --- | --- |
| `webhook_subscriptions` | One outbound subscription: `organization_id`, `subscription_id`, unique `name` per organization, nullable `project_id`, `target_url`, `event_types_json` (closed catalogue list), `schema_version` (1), `secret_reference`, `status` (`active`, `disabled`, `deleted`), `version`, `secret_updated_at`, `created_at`, `updated_at`, `deleted_at`. No secret value. |
| `webhook_inbound_endpoints` | One inbound trigger endpoint: `organization_id`, `endpoint_id`, unique `name` per organization, `project_id`, `workflow_id`, `workflow_version`, `service_identity_id`, `input_mapping_json`, `secret_reference`, `status` (`active`, `disabled`, `deleted`), `max_body_bytes`, `rate_limit_per_minute`, `replay_window_seconds`, `version`, `secret_updated_at`, timestamps. No secret value. |
| `webhook_events` | One captured platform event: `event_id`, `organization_id`, nullable `project_id`, `event_type`, `schema_version`, unique `event_key`, `subject_type`, `subject_id`, `payload_json` (the exact bounded envelope bytes used for delivery), `occurred_at`, `captured_at`, `expires_at`. |
| `webhook_deliveries` | One delivery per subscription and event: `delivery_id`, `organization_id`, `subscription_id`, `event_id`, `idempotency_key`, `status` (`pending`, `dispatching`, `succeeded`, `failed`, `unknown`), `attempts`, `timeout_seconds`, `lease_owner`, `lease_expires_at`, `next_attempt_at`, `last_error_code`, `last_error`, `response_status`, `created_at`, `updated_at`, `completed_at`, `expires_at`. Unique `(subscription_id, event_id)`. |
| `webhook_delivery_exceptions` | One visible exception for an unknown delivery outcome: `exception_id`, `organization_id`, `delivery_id`, `subscription_id`, `status` (`open`, `resolved`), `reason_code`, safe `detail`, `resolution_note`, timestamps. Never stores the event body or secret. |
| `webhook_inbound_receipts` | One request outcome receipt: `receipt_id`, `organization_id`, `endpoint_id`, `status` (`accepted`, `duplicate`, `rejected`), `reason_code`, `received_at`, `expires_at`, nullable `trigger_id`, and nullable provider `event_id`, `payload_hash`, `payload_bytes`. Accepted and duplicate rows always have those three fields; rejected rows may omit `event_id`/`payload_hash`/`payload_bytes` when the request is rejected before the body is read (for example disabled endpoint or oversized body). A partial unique index on `(organization_id, endpoint_id, event_id)` must apply **only where `status = 'accepted'`**. Duplicate and rejected receipts may keep the same event id for history, conflict and rate counting. Accepted and duplicate responses return the existing accepted receipt id and trigger id, not the history rows. |
| `webhook_inbound_triggers` | One durable workflow-start job: `trigger_id`, `organization_id`, `endpoint_id`, `receipt_id`, `event_id`, `request_key`, `project_id`, `workflow_id`, `workflow_version`, `service_identity_id`, `mapped_inputs_json`, `status` (`pending`, `dispatching`, `succeeded`, `failed`), `attempts`, `lease_owner`, `lease_expires_at`, `next_attempt_at`, `last_error_code`, `last_error`, nullable `run_id`, timestamps, `expires_at`. Unique `(organization_id, endpoint_id, event_id)` and unique `(organization_id, request_key)`; one accepted receipt creates at most one trigger job. |
| `webhook_event_cursors` | Durable per-organization cursor for the Operations event relay: primary key `(organization_id, source)` (for example source `operations`), `last_sequence`, `updated_at`. |

**Secrets in storage:** the host stores only a canonical `vault://webhooks/...`
reference. The managed vault stores the value under an opaque hashed key. No
secret, signature, authorization header, raw inbound payload, unmapped inbound
field, prompt, artifact content or free-text error text is stored in
`webhooks.db`.

### 4.3 Transactions and cross-store consistency

There is no distributed transaction between `webhooks.db`, `runs.db` and
`operations.db`. The design uses durable outboxes and idempotency instead:

- **Outbound capture:** an event and its fan-out delivery rows commit in one
  `webhooks.db` transaction. If capture is repeated, the unique event key
  returns the existing event and inserts no duplicate deliveries.
- **Operations event relay:** the host adapter reads
  `OperationsStore.ListBusinessEventsPage` after its stored cursor. It creates
  events/deliveries idempotently by `ops:{eventId}` and advances the cursor
  after the batch commits. A crash between the two replays the batch; unique
  keys absorb the replay. The relay does not write to `operations.db`.
- **Run lifecycle capture:** the host observer receives committed run
  transitions from `IWorkflowRunLifecycleObserver`. It writes capture rows
  idempotently by `run:{runId}:{sequence}`. If `webhooks.db` is unavailable, it
  appends the safe transition to a restricted spool file under the data
  directory and replays it on host start, like `OperationsRunObserver`.
- **Outbound delivery:** claim uses a lease in a transaction; dispatch calls one
  endpoint; result update requires the same lease owner. A crash after claim
  becomes claimable after lease expiry with the same delivery idempotency key.
- **Inbound receipt and trigger:** the accepted/rejected receipt and accepted
  trigger job commit in one `webhooks.db` transaction after verification and
  input validation. The trigger worker later calls `HostRunStarter` with a
  deterministic request key. A crash or retry either starts one run or returns
  the same run; `WorkflowRunApi` request-key idempotency closes the gap across
  stores.
- **Audit:** management and admitted inbound outcomes record mandatory audit
  before the success response. Accepted, duplicate and rejected inbound calls
  audit once the endpoint organization is known; rate-limited 429 responses
  write no audit row. Background delivery/trigger audit uses the same
  mandatory-background discipline; if audit is unavailable, the operation does
  not report success and stays retryable/visible.

### 4.4 Backup, restore and organization lifecycle

`webhooks.db` joins the host databases in `FullInstanceBackupService` snapshots
and restore validation. `HostBackupService` stays a partial host backup and is
not relabelled as full.

- `WebhooksStore.PurgeOrganization(organizationId)` deletes all webhook rows for
  that organization and is called on organization removal beside the existing
  Operations and Calendar purges. Organization removal fails and rolls back
  lifecycle state if the webhook purge fails, as it does for the other stores.
- `--reset-owner` purges `webhooks.db` organization data with the existing
  Operations and Calendar reset.
- Backup/restore tests must include active subscriptions, pending deliveries,
  unknown exceptions, inbound endpoints and trigger history, and must prove no
  secret value is inside the partial backup and the vault remains the only
  secret source. Full-instance backup includes the vault as it already does.
- Deleting a subscription or inbound endpoint removes its vault entry through
  the runtime admin route before marking the record deleted. If the vault is
  unavailable, deletion fails with a safe 503 and leaves the record in place so
  no orphan credential is left behind.

## 5. Event and payload contract

### 5.1 Event sources

**Decision:** v1 uses two host-owned event sources and one closed catalogue.

**Workflow run lifecycle.** This source comes from the committed run
notification through `IWorkflowRunLifecycleObserver`. A new host observer
captures this approved subset:

| Platform event type | Source run event | Meaning |
| --- | --- | --- |
| `run.queued` | `run.queued` | A run was queued. |
| `run.started` | `run.started` | Execution started. |
| `run.waiting_for_approval` | `run.waiting_for_approval` | A step is waiting for a human approval decision. |
| `run.resumed` | `run.resumed` | A waiting run resumed after approval or resume. |
| `run.changes_requested` | `run.changes_requested` | A reviewer requested changes. |
| `run.succeeded` | `run.succeeded` | The run succeeded. |
| `run.failed` | `run.failed` | The run failed. |
| `run.cancelled` | `run.cancelled` | The run was cancelled. |

Approval activity uses the existing run lifecycle names:
`run.waiting_for_approval` is the approval request; `run.resumed` and
`run.changes_requested` are the decision outcomes. The design adds no second
invented approval event that could disagree with the run store. Internal
actions `run.retry_requested` and `run.resume_requested` are not in v1.

**Operations business events.** This source comes from the existing immutable
`business_events` log through a host relay using
`OperationsStore.ListBusinessEventsPage` and a stored organization cursor.
The relay publishes only this v1 allowlist of exact `BusinessEventTypes`
names:

- operations: `operation.created`, `operation.updated`,
  `operation.state_changed`, `operation.closed`, `operation.cancelled`,
  `operation.link.created`, `operation.link.removed`;
- work items: `work_item.created`, `work_item.updated`,
  `work_item.status_changed`, `work_item.assigned`, `work_item.reassigned`,
  `work_item.completed`, `work_item.cancelled`,
  `work_item.dependency_added`, `work_item.dependency_removed`,
  `work_item.decision_requested`;
- decisions and commitments: `decision.recorded`, `commitment.created`,
  `commitment.due_changed`, `commitment.fulfilled`, `commitment.cancelled`,
  `commitment.at_risk`, `commitment.breached`;
- resources and definitions: `reservation.created`, `reservation.changed`,
  `reservation.cancelled`, `party.created`, `party.updated`,
  `team.created`, `team.updated`, `team.disabled`, `queue.created`,
  `queue.updated`, `queue.disabled`;
- automation failures: `trigger.failed`, `rule.run.failed`.

Operations event data keeps the validated `business_events.payload_json`
content. The relay does not publish `integration.event.received` (prevents a
feedback loop with external integrations), `notification.requested`,
`work_item.run_requested`, `work_item.run_dispatched`,
`operation.run.requested`, `operation.run.dispatched`,
`outbox.dispatch.failed`, `run.reconciled`, `trigger.fired`,
`trigger.slot_skipped`, or any `run.*` type. Workflow runs are captured by
the run observer, so relaying Operations run events would duplicate or
disagree with the run source.

### 5.2 Event envelope

Every outbound delivery body is one UTF-8 JSON object, built once and stored as
`webhook_events.payload_json`. Retries send the exact same bytes. Example:

```json
{
  "id": "wevt_01J...",
  "type": "run.waiting_for_approval",
  "schemaVersion": 1,
  "occurredAt": "2026-12-27T10:15:30Z",
  "organizationId": "org_...",
  "projectId": "proj_...",
  "subject": { "type": "run", "id": "run_..." },
  "correlationId": "request-key or null",
  "data": { "runSequence": 12, "status": "waiting_for_approval", "waitingStepId": "step_..." }
}
```

Rules:

- Required fields: `id`, `type`, `schemaVersion` (`1`), `occurredAt` (UTC ISO
  8601), `organizationId`, `subject` (`type` and `id`), and `data` (object).
  `projectId` and `correlationId` are present only when the source has a safe
  value.
- `id` is a new opaque platform event id. `type` is one of the closed v1 event
  types in §5.1. `schemaVersion` covers the envelope and payload contract.
- `subject` names the source entity with safe identifiers. `data` carries only
  the allowlisted safe fields for that type. It never includes prompts, run
  inputs, step outputs, artifact content, free-text error messages, record
  names/descriptions, personal fields, secrets, tokens, headers or signatures.
  Run event data is built from safe identifiers, status and safe waiting-step
  id; the run error message is not copied.
- The complete envelope is at most 16,384 UTF-8 bytes. Operations `data` keeps
  the existing `BusinessEventPayloadValidator` bounds (4,096 bytes). If a
  candidate event exceeds the envelope cap, capture writes a safe audit entry
  with reason `payload.too_large` and creates no deliveries. It does not
  truncate silently or fail the domain operation.
- Operations business events are organization-scoped in v1. Their envelope has
  no `projectId` unless the source payload carries an explicitly approved
  project identifier in future. Project-filtered subscriptions receive only
  events whose envelope has that `projectId`. The platform does not guess a
  project from unrelated records.
- No strict ordering guarantee exists across subscriptions, deliveries or
  retries. `occurredAt` and the source ids let receivers correlate events.
  Delivery is at least once; receivers must treat the event `id` and
  `Idempotency-Key` as dedupe keys.

### 5.3 Versioning

**Decision:** `schemaVersion` is `1` for this release. Event type names are
stable and come from the closed catalogue. Additive optional fields may be
introduced inside version 1 without a bump; receivers must ignore unknown
fields. A breaking payload or meaning change needs a new event type name and a
new subscription selection; the old type stays available for a documented
deprecation period. Adding a new event type to the catalogue is a catalogue
change with tests and docs, not an automatic subscription for existing
subscriptions.

### 5.4 Subscription filters and scopes

- A subscription belongs to exactly one organization and is created by a
  human with `webhooks.manage`.
- `projectId` is optional. When set, the project must be in the same
  organization, and only events whose envelope names that project are
  delivered. `projectId` is immutable after creation so history keeps one
  meaning. When absent, the subscription receives all matching organization
  events.
- `eventTypes` is a non-empty unique list from the closed v1 catalogue. No
  wildcard is supported in v1. Invalid, duplicate or empty lists are rejected.
- A subscription selects its own `schemaVersion` through the catalogue version;
  v1 management writes `schemaVersion: 1` and rejects other values until a
  later catalogue version exists.

## 6. Signing, delivery and secret rotation

### 6.1 Outbound request contract

Each delivery is one HTTPS `POST` with `Content-Type: application/json` and the
exact stored envelope bytes. Headers:

| Header | Value |
| --- | --- |
| `X-StoryForge-Delivery-Id` | Stable `delivery_id` for this subscription and event across retries. |
| `X-StoryForge-Event-Id` | Envelope `id`. |
| `X-StoryForge-Event-Type` | Envelope `type`. |
| `X-StoryForge-Timestamp` | Current attempt time in Unix seconds. |
| `X-StoryForge-Signature` | `sha256=<hex lowercase HMAC-SHA256(secret, "<timestamp>.<raw UTF-8 body>")>`. |
| `Idempotency-Key` | Stable delivery idempotency key derived from subscription id and event id. It does not change across retries or secret rotation. |

The HMAC input and header shape follow the existing Operations signed-webhook
form so one helper can sign and verify both. Platform event headers add event
routing; the shared constant-time comparison stays the verifier.

**Target policy:** the target must be an absolute `https` URL with a public
host and no credentials or fragment, at most 1,024 characters. Saving
rejects literal private/non-public addresses and private DNS answers when DNS
is available. Dispatch re-resolves every answer, refuses redirects and pins the
connected public address through the shared egress policy. HTTP, loopback,
link-local, metadata, private, reserved and non-public IPv6 destinations are not
allowed, even if an operator asks for them. TLS certificate validation stays
enabled. A destination that is blocked or redirects is a final failure, not a
retry loop.

### 6.2 Retry, timeout and unknown outcome

**Decision:** delivery defaults are:

- **Attempt timeout:** 10 seconds per attempt, bounded in the worker.
- **Attempts:** each delivery may be attempted up to 5 times (initial attempt
  plus four retries).
- **Backoff:** bounded exponential backoff starting at 30 seconds and doubling
  on each retry, capped at 15 minutes. A later attempt is not claimed before
  `next_attempt_at`.
- **Response handling:** status code only. Response bodies are not stored or
  logged; a success stores the 2xx status and completes the delivery.
- **Retryable failures:** no request was sent (connect/DNS failure before send,
  except a blocked or invalid destination), HTTP 408, 429 or 5xx, or a missing
  or unavailable vault secret while attempts remain. Retry with the same
  delivery id and idempotency key.
- **Final failures:** blocked destination, invalid configuration, redirect,
  other 3xx/4xx responses or a disabled/deleted subscription. Mark `failed`
  with a safe error code and keep it in history for manual retry when the cause
  is corrected. Manual retry of a `failed` delivery creates a new attempt cycle
  and keeps the same delivery id.
- **Unknown outcome:** a timeout or transport error after the request was sent,
  or a 2xx response that cannot be recorded, marks `unknown`. The delivery is
  never retried automatically or by manual retry. The module creates one open
  delivery exception with the same safe reason code. Resolving the exception
  records a note and closes it; it does not replay the request and does not
  prove what the receiver did.
- **Disable/delete:** a disabled or deleted subscription gets no new fan-out.
  Pending deliveries fail visibly with `subscription.disabled` or
  `subscription.deleted` and are not retried. A dispatcher re-checks the
  subscription before sending an in-flight claim and refuses a send after
  disable/delete. Deleting removes the vault secret as §4.4 states.

History records attempts, status, safe error code, response status, timestamps
and completion time. It never stores request headers, signatures, response
bodies, event bodies in error rows or secret values. Exception detail is a
bounded safe sentence and reason code.

### 6.3 Secret storage and rotation

**Decision:** secrets live only in the existing managed runtime vault. The host
adds canonical references and admin-only runtime routes; it adds no environment
fallback, config-file secret or second key hierarchy.

Canonical references:

- outbound subscription: `vault://webhooks/subscriptions/{organizationId}/{subscriptionId}`;
- inbound endpoint: `vault://webhooks/inbound/{organizationId}/{endpointId}`.

Runtime vault entries use the existing `_ScopedSecretService` pattern with a
new `webhook-` entry prefix and an opaque SHA-256 hash of the organization and
resource id. Runtime admin routes, requiring the existing admin scope:

- `GET /v1/admin/webhooks/{kind}/{organizationId}/{webhookId}/secret` returns
  non-secret status (`secretSet`, `restartRequired`, `warning`);
- `PUT /v1/admin/webhooks/{kind}/{organizationId}/{webhookId}/secret` sets,
  replaces or removes (`secret: null`) one secret and returns status only;
- `POST /v1/admin/webhooks/{kind}/{organizationId}/{webhookId}/secret/resolve`
  returns the value only to the host runtime for signing or verification.

`kind` is `subscriptions` or `inbound`. The runtime writes a mandatory
`webhook.secret.updated` audit under `credentials` with action, target ids and
non-secret status, using the existing credential write/rollback/audit helper.
The response never carries the secret after a write; logs never include it.

Host management routes proxy set/rotate/remove and non-secret status under
`webhooks.manage`, human-only. A saved subscription or endpoint shows only
`secretSet` and `secretUpdatedAt`; no GET route returns the stored value.
Secret status is read from the runtime vault on demand; if the runtime is
unavailable the UI shows an unavailable state, not a false "not set" state.

**Rotation:** v1 uses one active secret per subscription or endpoint. Setting a
new secret replaces the vault value and updates `secret_updated_at`; setting
the same route again is a rotation. The old secret stops working immediately.
The UI warns that the receiver or sender must be updated to the new secret.
Workers resolve the current secret at dispatch/verification, so a queued retry
after rotation signs or verifies with the new secret. Pending deliveries do not
store a secret. Removing a secret makes inbound verification fail closed until
a secret is set again. Outbound deliveries retry with `secret.unavailable`
while attempts remain, then fail visibly; a manual retry works after a secret
is set. The record stays in place. Two-secret overlap is not in v1; see §11
for the reopen condition.

## 7. Inbound receiver and workflow trigger contract

### 7.1 Endpoint configuration

**Decision:** v1 supports one inbound mapping kind: **start a typed workflow
run**. It does not add Operations event or work-item mapping to the platform
receiver. Existing Operations inbound endpoints remain the way to create
Operations events/work items; duplicating that mapping here would couple the
platform module to Operations and widen a second mapping catalogue.

An inbound endpoint binds to:

- one organization;
- one active project in that organization;
- one published workflow id and version in that organization (never a draft);
- one active service identity in that organization with current
  `workflow.execute` access to the project;
- one input mapping, one secret reference, status and the bounds below.

Create/update loads the published workflow version and validates the mapping
against its declared inputs. Unknown workflow/version, draft version,
archived or wrong-organization project, disabled or wrong-organization service
identity, unknown input name or missing required input mapping is rejected
before saving. The endpoint save never embeds a workflow definition or copies
package files. At receive/dispatch time the worker re-checks the project,
workflow/package and identity; permissions are re-checked by `HostRunStarter`.
A target that disappears later becomes a visible failed trigger with a safe
error code, not a privilege escalation or a silent success.

### 7.2 Mapping grammar

`input_mapping_json` is a closed JSON object:

```json
{
  "inputs": {
    "customerId": { "from": "body", "path": "/customer/id" },
    "priority": { "from": "body", "path": "/priority" },
    "source": { "from": "constant", "value": "external-webhook" }
  }
}
```

Rules:

- Only the top-level key `inputs` exists. Unknown keys are rejected.
- Each key in `inputs` is a declared workflow input name. Mapping an undeclared
  input is rejected. Every required workflow input needs a mapping (a workflow
  input has no implicit default in the current package contract).
- Each mapping value is one of two closed forms:
  - `{ "from": "body", "path": "/json/pointer" }` reads the request JSON body
    at one RFC 6901 JSON Pointer. The pointer is bounded (at most 256 characters
    and 8 segments), must start with `/` and is validated for syntax at save.
    A missing pointer rejects a required input; for an optional input it omits
    that input.
  - `{ "from": "constant", "value": <string|number|boolean> }` supplies one
    bounded scalar (string at most 512 characters; finite number; boolean).
- No expressions, templates, defaults computed at run time, loops, scripts,
  SQL, URLs, headers, secrets or provider/model overrides are allowed in a
  mapping. A body value is data for a workflow input, not code or configuration.
- The mapped inputs object is capped at 16,384 UTF-8 bytes and must validate
  against the target workflow's input contract with the existing workflow
  value validation. Invalid type, shape, missing required value or malformed
  JSON rejects the request before a trigger job is created.
- Only the mapped inputs are stored with the trigger job. The raw inbound body
  is parsed in memory and is not stored. APIs, logs and audit never return or
  record mapped input values; they record ids, counts, status and safe codes.

### 7.3 Receiver route and verification

**Decision:** the public callback route is
`POST /api/webhooks/inbound/{endpointId}`. The endpoint id is public routing
metadata; the secret is the authentication. Like the Operations inbound route,
this exact POST path is exempt from the Network-mode session/CSRF gate and
RBAC route policy. No other `/api/webhooks` path or method is exempt.

Headers:

| Header | Rule |
| --- | --- |
| `X-StoryForge-Event-Id` | Required. Safe token of at most 128 characters. Idempotency key within the endpoint. |
| `X-StoryForge-Timestamp` | Required. Unix seconds inside the endpoint replay window. |
| `X-StoryForge-Signature` | Required. `sha256=<hex>` HMAC-SHA256(secret, `"<timestamp>.<raw UTF-8 body>"`), compared in constant time. |

`Content-Type` must be `application/json` (optional charset). The body must be
one UTF-8 JSON object within `max_body_bytes`.

Endpoint bounds match the existing Operations inbound controls for a familiar
operator contract: `max_body_bytes` 256–1,048,576 (default 16,384),
`rate_limit_per_minute` 1–600 (default 60), `replay_window_seconds`
30–86,400 (default 300). Body read is streamed and capped before parse.

Check order and outcomes:

1. Unknown endpoint id: `404` with a generic body. No organization is known, so
   no organization audit event is written.
2. Rate limit: count receipts for this endpoint in the last 60 seconds before
   reading the body or checking secrets. At or over the limit, return `429`
   `rate.limited` with no receipt and no audit row, so an unauthenticated flood
   cannot grow storage. Accepted, duplicate and rejected receipts all count;
   each admitted request writes at most one receipt, so one endpoint can write
   at most `rate_limit_per_minute` receipt rows per window.
3. Endpoint not active: `403`; record rejected receipt/audit
   `endpoint.disabled`. Rejected responses never include a receipt id or
   trigger id.
4. Oversized body: `413`; record a rejected receipt and audit with reason
   `payload.too_large`.
5. Resolve the endpoint secret from the managed vault. Missing vault entry or
   unavailable vault fails closed as `503` `secret.unavailable`; record a
   rejected receipt/audit when audit is available.
6. Verify headers, replay window and HMAC in constant time. Missing or invalid
   event id, timestamp or signature returns `401` `signature.invalid` or
   `timestamp.expired` with a rejected receipt/audit and no payload mapping.
   No duplicate lookup happens before this step.
7. Duplicate/conflict check, after authentication and the rate limit: look up
   an accepted receipt for the same endpoint and event id.
   - Same payload hash: insert a `duplicate` receipt row for history and rate
     counting, write mandatory audit `webhook.inbound.duplicate`, create no new
     trigger job, and return `200` with the existing accepted receipt id and
     trigger id (if any).
   - Different payload hash: insert a `rejected` receipt with reason
     `event.conflict`, write rejected audit, and return `409` `event.conflict`.
8. Parse JSON, apply the mapping and validate typed inputs. Invalid JSON, a
   missing/invalid mapped value or an invalid constant returns `400`
   `trigger.invalid_input` with a rejected receipt/audit.
9. In one `webhooks.db` transaction, insert the accepted receipt and the pending
   trigger job with the deterministic request key. The partial unique index
   ensures one accepted receipt per endpoint/event id. Return `202` with
   `accepted: true`, `duplicate: false`, `receiptId` and `triggerId`. A
   unique-key race is handled as the duplicate path in step 7 and never creates
   a second trigger job.

Only a caller that passed signature verification receives accepted/duplicate
identifiers. Error responses use generic safe bodies and never echo signature
values, secrets, headers, payload values, mapped inputs or internal paths.
Admitted accepted, duplicate and rejected outcomes write mandatory audit with
safe metadata only; rate-limited 429 responses write none. Audit unavailable
fails closed for accepted/rejected work.

### 7.4 Trigger job execution

A pending job stores only the mapped inputs, target identifiers, service
identity and request key. A single host worker claims jobs in bounded batches
with leases:

1. Re-check endpoint active and not deleted, project active and in the endpoint
   organization, published workflow version available, service identity active
   and in the organization. A disabled/deleted endpoint or missing target is a
   final failure (`endpoint.disabled`, `trigger.unavailable`).
2. Rebuild the service actor (`service` identity, organization scope, project
   role, `run`/`read` scope) and call
   `IHostRunStarter.StartForActorAsync(actor, command, requestId)` with:
   - `ProjectId`, `WorkflowId`, `WorkflowVersion` from the endpoint record;
   - the stored mapped `Inputs` object;
   - no payload-supplied provider, model, credentials or connection overrides;
   - a deterministic `RequestKey` derived from the endpoint id and event id and
     bounded to the run-start 128-character safe-key limit.
3. On success, store `run_id`, mark `succeeded`, audit `webhook.trigger.dispatched`
   and stop. A reused run from a previous ambiguous attempt is a success with
   the same run id.
4. Retry 5xx, 429 and transient host errors up to 5 attempts with the same
   bounded backoff as delivery. 400/401/403/404/409 failures are final and
   visible. The job worker never writes to `runs.db` and never bypasses run
   validation, snapshots, authorization or audit.
5. A failed job can be manually retried through the management API with the
   same request key. A succeeded job cannot be retried, so a retry cannot create
   a second run.

The caller's `202` means the signed event was accepted and a durable trigger
job exists. It does not mean the workflow run succeeded; the receipt/trigger
history and the run page show the later result. A failed trigger records a safe
error code and never exposes mapped input values.

## 8. Permissions, audit, API and UI

### 8.1 RBAC and route protection

**Decision:** add one permission: `webhooks.manage`.

- It is organization-scoped and human-only. Owner and Administrator receive it
  through the normal built-in role matrix. Manager, Contributor and Viewer do
  not. Agents and service identities never receive it, even if they have
  workflow or project permissions.
- Every management route under `/api/webhooks` requires `webhooks.manage` and
  `humanOnly: true` in `RbacAuthorization`; the API remains authoritative when
  the UI hides controls. Cross-organization resource ids return the existing
  404/403 hiding behavior.
- The public inbound callback is the only exception: exact `POST`
  `/api/webhooks/inbound/{endpointId}` is added beside the Operations callback
  in the Network gate and RBAC public-path handling. Management routes,
  secrets and history are never public.
- Runtime vault routes use the existing runtime admin scope/token, not a human
  session and not `webhooks.manage`. Host secret management routes use
  `webhooks.manage` and proxy to those runtime routes.

### 8.2 Audit

Add `webhooks` to `AuditContract.Categories`. Use the existing hash-chained audit
trail and mandatory preflight/rollback discipline. Audit metadata is safe ids,
counts, types, status, attempt counts and reason codes only; it never contains
secrets, target URLs with query strings, payloads, mapped inputs, request
headers, signatures, response bodies or raw error text.

| Event type | Category | When |
| --- | --- | --- |
| `webhook.subscription.created`, `.updated`, `.disabled`, `.enabled`, `.deleted` | `webhooks` | Subscription management changes. |
| `webhook.endpoint.created`, `.updated`, `.disabled`, `.enabled`, `.deleted` | `webhooks` | Inbound endpoint management changes. |
| `webhook.secret.updated` | `credentials` | Secret set, rotate or remove, including runtime vault writes. |
| `webhook.delivery.succeeded`, `.failed`, `.unknown`, `.retried` | `webhooks` | Terminal or retry delivery and manual retry outcomes. |
| `webhook.delivery_exception.resolved` | `webhooks` | A human closes an unknown-outcome exception; no replay. |
| `webhook.event.dropped` | `webhooks` | Capture skipped an event for a safe reason such as `payload.too_large`. |
| `webhook.inbound.accepted`, `.duplicate`, `.rejected` | `webhooks` | Inbound outcome for a known endpoint. |
| `webhook.trigger.dispatched`, `.failed`, `.retried` | `webhooks` | Trigger job result or manual retry. |

Management mutations, secret changes and admitted inbound outcomes are
mandatory audit; rate-limited 429 responses write none. If the audit trail is
unavailable, these operations fail closed. Background delivery and trigger
writes use mandatory-background audit and keep the row pending/visible when
audit cannot be recorded; they never mark success without audit.

### 8.3 Management API

All routes are under `/api/webhooks`, require `webhooks.manage`, resolve the
active organization from the human caller and use the existing idempotency,
ETag/If-Match, problem-detail, OpenAPI and generated-type conventions.

| Area | Routes |
| --- | --- |
| Catalogue and overview | `GET /api/webhooks` overview counts/recent safe rows; `GET /api/webhooks/event-catalogue` closed v1 catalogue with descriptions and schema version. |
| Subscriptions | `POST /api/webhooks/subscriptions`; `GET` and `PATCH /api/webhooks/subscriptions/{subscriptionId}`; `DELETE /api/webhooks/subscriptions/{subscriptionId}`; `PUT` and `DELETE /api/webhooks/subscriptions/{subscriptionId}/secret` (set/rotate/remove; no secret value in responses). |
| Deliveries and exceptions | `GET /api/webhooks/deliveries` with bounded filters (subscription, status, time, cursor/limit); `GET /api/webhooks/deliveries/{deliveryId}`; `POST /api/webhooks/deliveries/{deliveryId}/retry` (failed only); `POST /api/webhooks/delivery-exceptions/{exceptionId}/resolve` with a bounded note. |
| Inbound endpoints | `POST /api/webhooks/inbound-endpoints`; `GET` and `PATCH /api/webhooks/inbound-endpoints/{endpointId}`; `DELETE /api/webhooks/inbound-endpoints/{endpointId}`; `PUT` and `DELETE /api/webhooks/inbound-endpoints/{endpointId}/secret`. |
| Inbound history | `GET /api/webhooks/inbound-receipts` with bounded filters; `GET /api/webhooks/inbound-triggers` with bounded filters; `POST /api/webhooks/inbound-triggers/{triggerId}/retry` (failed only). |
| Public receiver | `POST /api/webhooks/inbound/{endpointId}` — HMAC-authenticated, no human session (§7.3). |

Writes require `Idempotency-Key` and follow the existing ETag/If-Match rules for
versioned records. A write that changes state and its mandatory audit use the
existing rollback pattern; a failed audit rollback does not report success.
OpenAPI app contract, generated UI types and drift checks are part of the
implementation issues, not this design record.

### 8.4 UI

The web client adds one `/webhooks` page with tabs for **Subscriptions**,
**Inbound endpoints**, **Deliveries** and **Inbound history** (receipts and
triggers). It follows existing shell, navigation, design-system and
accessibility conventions.

- Subscription forms show the closed event catalogue, optional organization or
  project scope, target URL, enable/disable/delete, secret status, last secret
  update and a one-time secret entry/rotate/remove action. Stored secrets are
  never shown after save. The rotation warning states that the receiver must
  trust the new secret immediately.
- Inbound endpoint forms select project, published workflow version and active
  service identity; they edit the typed mapping rows per declared input and show
  body/rate/replay bounds. The receiver route is shown for copy. Secret controls
  match subscriptions and never reveal stored values.
- Delivery history shows state, attempts, response status, safe error code,
  time and subscription; failed deliveries offer bounded retry. Open delivery
  exceptions show the safe reason and a resolve-with-note action; they never
  offer replay for an unknown outcome.
- Inbound history shows receipt status/reason/event id and trigger status, safe
  error code and linked run id when present; failed trigger jobs offer manual
  retry.
- Every view has permission-denied, loading, empty, stale/ETag conflict, vault
  unavailable and general error states. Controls have labels and keyboard
  access; colour is not the only status signal.

## 9. Threat model and controls

| Threat | Attack or failure | Controls in this design | Tests required in child issues |
| --- | --- | --- | --- |
| Secret disclosure | A secret leaks through API, UI, audit, logs, error text, DB or a partial backup; an old or removed secret still works. | Vault-only references; opaque hashed vault keys; admin-only runtime routes; host write-only secret routes with no GET value; fail closed on missing/unavailable/corrupt vault; redaction in logs/audit/errors; partial backup excludes vault. | Round-trip set/rotate/remove/status; known secret value never appears in responses/logs/audit/DB; unavailable/corrupt vault fails closed; backup test. |
| SSRF, DNS rebinding and redirect abuse | A subscription target points to loopback, link-local, metadata, private, reserved or rebinding DNS; a 3xx redirects the signed request elsewhere; URL userinfo leaks credentials. | Public HTTPS only; no userinfo/fragment; IP and hostname policy at save and dispatch; resolve all answers and pin connected public socket; refuse redirects; TLS validation; one extracted policy shared with Operations. | Literal and DNS private ranges (IPv4/IPv6), rebinding/multi-answer, redirect, userinfo, malformed URL, socket pin and timeout tests. |
| Inbound spoofing, replay and duplicate race | An attacker forges events, replays a captured request, races one event id or floods an endpoint. | Required event id, timestamp and constant-time HMAC; replay window 30–86,400 seconds; replay-window check; unique accepted receipt per endpoint/event; same event id with a different hash rejected; body cap, rate limit and generic errors; unknown id 404. | Bad/missing signature, stale timestamp, replay, same-id conflict, concurrent duplicate race, body cap, rate limit and unknown endpoint tests with fake clock/secret resolver. |
| Untrusted payload and workflow escalation | A payload injects expressions, URLs, SQL, credentials or extra inputs; an inbound trigger runs with broader authority than a human granted. | Closed mapping grammar (body pointer or scalar constant only); validate mapped inputs against published workflow contract; no raw payload stored; named active service identity per endpoint; all starts through `HostRunStarter.StartForActorAsync` with RBAC/project re-check; no payload provider/model/connection overrides. | Unknown/undeclared inputs, missing required values, type mismatch, invalid JSON/pointer, disabled identity/project, lost permission, request-key retry and no-direct-run-write tests. |
| Cross-organization or cross-project leakage | A caller reads or changes another organization's subscription, endpoint, history or secret; a project subscription receives unrelated events. | Organization/project scope on every row and query; cross-organization 404/403 hiding; project filter immutable and exact; no cross-module SQLite reads; safe envelope/allowlist; no payload in history/audit. | Two-organization CRUD/history/secret isolation; project filter match and non-match; Operations project event not guessed; allowlist/exclusion tests. |
| Feedback loops | A platform delivery or Operations integration event retriggers work indefinitely. | `integration.event.received` and internal notification/outbox/run-request events are excluded from the v1 catalogue; outbound delivery creates no inbound platform event; explicit non-wildcard event filters; bounded rate/retry/attempt counts. | Excluded type is never captured; outbound success does not create an event or trigger; repeated inbound duplicate returns duplicate without a new run. |
| Resource exhaustion and outage | A slow receiver blocks dispatch, an oversized body consumes memory, or a failed database/audit fills the host. | Bounded body/URL/payload sizes; per-endpoint rate and replay caps; 10-second attempt timeout; 5 attempts; exponential backoff; bounded worker batches; leases; response bodies ignored; ordinary domain work never fails because webhook capture/store failed. | Hanging receiver timeout, large response/body, batch/lease recovery, restart replay, backoff and worker shutdown tests. |
| Repudiation and audit tampering | A user denies changing a subscription or rotating a secret; a background worker hides a failed delivery. | Existing hash-chained audit trail; mandatory management and admitted inbound audit with preflight; mandatory-background audit for workers; safe metadata; rollback on failed audit; visible exception/status records. | Audit success/denial/unavailable tests, secret rotation audit action/metadata, no secret/payload in audit, failed audit prevents success. |
| Session/CSRF exposure | A browser session is tricked into calling management routes; the public receiver is confused with an authenticated API route. | Management routes use existing session/CSRF gate plus human-only `webhooks.manage`; only exact POST inbound path is exempt from session/CSRF, and it authenticates by HMAC; no cookies accepted for inbound. | Network-mode public callback succeeds without session; other methods/paths need auth; CSRF denied on management writes; denied-role UI/API tests. |
| External acceptance overclaim | Deterministic tests pass but a real external receiver behaves differently. | Separate local deterministic fake HTTP evidence from live acceptance; no live receiver claim in design or default tests; docs name the optional customer-operated receiver. | Fake HTTP server tests; documented external verification procedure and remaining limit. |

## 10. Retention, cleanup and limits

**Decision:** default retention is **30 days** for webhook event, delivery,
exception, receipt and trigger history. The installation environment variable
`STORYFORGE_WEBHOOK_RETENTION_DAYS` may set the value from 1 to 365; unset or
invalid values use 30. Retention is an operational limit, not a per-record
promise.

- A bounded cleanup run at startup and periodically deletes expired terminal
deliveries (including `unknown` deliveries whose exception is resolved),
  expired receipts, failed/succeeded trigger jobs, resolved exceptions and
  events that no retained delivery/exception still needs. An event stays while
  any linked delivery is `pending`, `dispatching` or `unknown` with an open
  exception, and while an exception is open. Resolved `unknown` deliveries are
  terminal for retention: after resolution and normal retention, they expire
  with their event. Open exceptions and their evidence stay visible until
  resolved.
- Deleted subscriptions and endpoints remain as soft-deleted rows while
  retained history references them, then are purged by cleanup. Their vault
  secret is removed at deletion time (§4.4).
- Cleanup runs in bounded batches and never deletes an active subscription,
  active endpoint, pending work or open exception. Audit records follow the
  audit trail's own retention, not this timer.
- No raw inbound body is ever stored, so no payload-specific cleanup is needed.
  Mapped inputs are stored only in the trigger job and expire with it.
- A stopped host does not lose queued work; cleanup only removes expired
  terminal history. Backup size follows the 30-day default unless the operator
  changes retention.

## 11. Limits, non-goals and reopen conditions

**Limits and non-goals in v1:**

- No webhook code, route, secret, URL or HTTP client inside a workflow package.
- No arbitrary script, expression language, template, SQL, URL fetch or
  provider/model override in an inbound mapping. Only one JSON Pointer read or
  one scalar constant per declared workflow input.
- No inbound Operations event or work-item mapping in the platform receiver;
  existing Operations inbound endpoints keep that role.
- No strict ordering, exactly-once delivery or replay of an unknown outcome.
  Delivery is at least once with idempotency keys and visible exceptions.
- No dual-secret overlap rotation. One active secret per subscription/endpoint;
  cutover is immediate and explicit.
- No outbound HTTP, loopback, private or reserved destinations, even when an
  operator requests them.
- No vendor-specific signature schemes or payload transforms (for example Stripe
  or GitHub formats). The generic StoryForge HMAC contract is the v1 contract.
- No live public external receiver, public Internet sender or public TLS
  reverse-proxy acceptance in repository tests. A local host test uses a real
  signed HTTP sender through a local TLS reverse proxy; operator checks for
  public DNS, TLS and network paths remain external evidence.
- No new paid service or package dependency is required. SQLite, ASP.NET Core,
  `HttpClient` and the existing runtime vault cover the design.

**Reopen conditions:**

- **Two-secret rotation:** reopen if operators need zero-downtime rotation for
  receivers or senders that cannot cut over immediately. Add a previous secret
  with an explicit short expiry and status, not an indefinite old secret.
- **Strict ordering:** reopen if a real subscriber cannot reconcile `occurredAt`
  and ids and needs ordered partitions. That requires a per-subscription queue
  contract and is not an automatic retry change.
- **Inbound Operations mapping:** reopen if callers need Operations records from
  the platform endpoint; prefer documenting the existing Operations endpoint or
  adding a separately approved trigger kind.
- **Catalogue growth:** new event types require a catalogue change, safe payload
  tests and docs; new source modules need an explicit capture adapter. Existing
  subscriptions never receive new types automatically.
- **New signing scheme:** reopen only for a concrete provider requirement; do
  not add per-vendor code paths without a second real case.

## 12. Acceptance mapping and child issues

### 12.1 Mapping to issue #1129

| #1129 acceptance criterion | Where this record answers it |
| --- | --- |
| Compare reuse options against existing Operations components and choose one boundary. | §2 evidence and §3 options/decision: separate host module with shared extracted transport/vault/audit/run boundaries; Operations catalogue unchanged. |
| Record threat model, event/payload contract, signing, rotation, retry, dedupe, audit, permission and retention decisions. | §5 event catalogue/envelope/versioning; §6 signing/retry/rotation; §7 inbound receiver/dedupe/typed mapping; §8 RBAC/audit/API/UI; §9 threat model; §10 retention. |
| Propose small, independently testable follow-up issues; no workflow-package-specific webhook code. | §3.2 and §12.2; child issues #1142–#1145; §11 excludes package code and arbitrary mapping. |
| No code implementation in the spike. | Status and §12.2: this record only; all children stay blocked until approval. |

### 12.2 Mapping to child implementation issues

| Issue | Scope in this design | Dependency note |
| --- | --- | --- |
| #1142 (W1) | `StoryForge.Webhooks` project, `webhooks.db` initial schema/migration for subscriptions and inbound endpoints, closed catalogue definitions, subscription/inbound endpoint records and validation, management API routes, vault references and runtime secret routes, RBAC permission/route policy and audit category foundation. | First implementation issue. Scope amendment recorded here for approval: #1142 also creates the shared host transport helper extracted from Operations (egress policy, DNS pin, HMAC helpers, safe response) and updates Operations to call it with unchanged contract/tests. #1143 and #1144 consume it, so they need no new dependency between them. |
| #1143 (W2) | Additive `webhooks.db` migration for events, deliveries, exceptions and cursors; event capture for run lifecycle; Operations business-event relay; outbound dispatcher; retries/backoff/leases; unknown-outcome exceptions; delivery history API and delivery/event retention cleanup. | Depends on #1142; consumes the shared transport helper and secret routes. Scope amendment recorded here for approval: delivery uses its own `webhook_deliveries` queue and worker in `webhooks.db` with the shared transport and same outbox safety contract; it does not write Operations tables or add a second egress/signing/SSRF implementation. |
| #1144 (W3) | Additive `webhooks.db` migration for receipts and triggers; inbound receiver route and public gate exception; signature/replay/rate/body/dedupe checks; typed mapping validation; trigger worker through `HostRunStarter`; trigger/receipt history API and receipt/trigger retention cleanup. | Depends on #1142; uses the shared HMAC helper and vault routes from #1142. No Operations mapping and no package code. |
| #1145 (W4) | `/webhooks` UI tabs, management forms, one-time secret entry/rotation/removal, delivery/receipt/trigger history, retry and exception-resolution actions, accessible/error/denied states and docs. | Depends on #1142–#1144 APIs; does not implement server behaviour. |

This record was approved on 2026-12-27 in
[#1129](https://github.com/schbubba/StoryForge/issues/1129#issuecomment-8108916966);
#1129 is closed. The #1142–#1144 scope amendments in §3.2, §4.2 and this table
are recorded in the child issues. #1142 (catalogue, subscriptions, inbound
endpoint records, secrets and the shared transport) and #1143 (delivery
migration, run capture, Operations relay, outbound dispatcher, retries and
unknown exceptions, delivery history API and retention cleanup) are implemented
with deterministic tests and the operator runbook in [webhook operations](../webhooks.md).
#1144 (inbound receiver and typed triggers) and #1145 (the `/webhooks` UI) are
also complete, with component tests, browser E2E coverage and updated docs.

