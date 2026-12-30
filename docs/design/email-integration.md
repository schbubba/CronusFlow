# Email integration foundation

Status: **approved design record for issue #1133**, amended by maintainer
decisions A10–A13 and A19 on 2026-12-27 and written against `main` at
`6a7293e`. This record is the approved design. Issue #1154 implements only the
shared connection, consent, managed-vault and settings-UI foundation; drafts,
approval/send queue, provider adapters, inbound ingestion and provider network
send remain unimplemented and belong to #1155–#1159. Those child issues stay
blocked until their scope is explicitly approved.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the proposed choice for review. A later approval decides it.

Related documents: [target architecture](architecture.md),
[business operations layer](business-operations-layer.md),
[business operations Phase 0 decisions](archive/business-operations-phase0-decisions.md),
[organization and RBAC](organization-rbac.md),
[protected workflows](protected-workflows.md),
[provider credentials](provider-credentials.md),
[platform webhooks](platform-webhooks.md),
[platform calendar](platform-calendar.md),
[security audit](security-audit.md),
[security overview](../security-overview.md),
[backlog index](../backlog/README.md), and
[documentation index](../README.md).

## 1. Summary

**Goal:** add an optional business email integration where the mail provider
stays the system of record while StoryForge adds structured drafts, mandatory
human approval, an audited send queue, inbound email triggers and safe links to
projects and Operations records.

The design has four jobs:

1. **Connections.** An organization connects a mailbox through a local
   SMTP/IMAP server, Gmail API or Microsoft Graph. Connection metadata and
   project grants live in `email.db`; credentials live only in the managed
   runtime vault.
2. **Drafts and approval.** A human or a host-mediated workflow boundary
   creates an immutable draft version. A human with send permission approves or
   rejects the exact version. No automatic path sends without that approval.
3. **Audited send queue.** Approval queues one durable send row with a
   deterministic idempotency key. Definite transient failures retry within
   bounds; a timeout or ambiguous provider response becomes `unknown` and opens
   an exception that is never replayed automatically.
4. **Inbound triggers.** A host worker polls an allowed mailbox, records a
   safe receipt, deduplicates the message, maps an allowlisted envelope into
   typed inputs of a published workflow and starts the run through the existing
   host run boundary.

Workflow packages stay declarative. A package never contains an email
password, OAuth token, SMTP/IMAP host, mailbox query, recipient list or provider
client. No child issue adds mail credentials or network clients to a package.

**Provider decision:** the local SMTP/IMAP adapter is the first live slice.
Gmail API and Microsoft Graph/Outlook are optional, disabled-by-default
providers added after the shared connection, draft, approval and send contract
exists. The default install needs no paid email service, external account or
public callback URL.

**System-of-record decision:** the provider mailbox remains the system of
record for delivered messages, sent copies, threads and mailbox state.
StoryForge stores bounded draft versions and approval evidence until the send
is terminal, then keeps only safe send metadata and provider message/thread
references for the retention window. StoryForge does not mirror a mailbox or
import message bodies into its database. Attachments reference existing
project artifact versions; they are not copied into `email.db`.

**Non-goals:** no mailbox UI, no bulk or marketing sender, no calendar
invitation or iTIP/iMIP delivery, no external relay service sold or hosted by
StoryForge, no automatic calendar or Operations record creation from inbound
mail, and no workflow-package access to mail secrets. Google and Microsoft
live consent, verification and tenant approval are external acceptance, not
deterministic repository tests.

## 2. Existing evidence

The design reuses the following code and records. Paths are relative to the
repository root.

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Managed runtime vault | `src/inference/storage/vault.py` and `vault_key.py` provide the encrypted vault. `src/inference/storage/connections.py` has hashed vault entries for user connections, Calendar (`calendar-<sha256>`), Operations (`integration-<sha256>`) and webhooks (`webhook-<sha256>`). Admin-only runtime routes in `src/inference/api/routes.py` write or resolve one entry and return only non-secret status. | Add one `connection-email-<sha256(org/connection)>` vault entry and an admin-only email secret route pair. Keep the opaque `vault://email/{organizationId}/{connectionId}` reference in the connection row. Do not add environment fallback or a second vault. |
| Host vault adapters | `dotnet/src/StoryForge.App/Web/Calendar/RuntimeCalendarSecretVault.cs`, `Web/Operations/RuntimeIntegrationSecretResolver.cs` and `Web/Webhooks/WebhooksSecretVault.cs` wrap `ProviderSettingsTransport` and fail closed with safe errors. `Web/Calendar/CalendarSecretVault.cs` and `Webhooks/WebhooksSecretVault.cs` define host-side ports. | Add `RuntimeEmailSecretVault` and `IEmailSecretVault` with set, status, remove and resolve operations. Secret values cross the admin runtime boundary only for vault write or provider dispatch. |
| OAuth connection pattern | `Web/Calendar/CalendarGoogleOptions.cs` is disabled by default, reads non-secret settings only from `StoryForge:GoogleCalendar`, and requires the OAuth client secret from a named environment variable. `Web/Calendar/CalendarOAuthStateStore.cs` holds in-memory state bound to user, organization, owner type and allowlisted return route; it has no provider field, does not recheck the redirect URI on consume and is single-process only. `Web/Calendar/CalendarConnectionEndpoints.cs` and `CalendarConnectionRuntime.cs` validate the granted scope exactly, store the token bundle in the vault, create the connection, audit safe metadata and support refresh and disconnect. `Web/Calendar/GoogleCalendarProvider.cs` defines the provider seam and a deterministic fake. | Reuse the disabled-by-default feature gate, explicit OAuth configuration, PKCE, exact scope check, vault-before-row ordering, rollback and safe audit for Gmail and Graph. Define a new `EmailOAuthStateStore` that also binds provider and redirect URI, consumes state atomically, and documents its single-process limitation; do not rely on the Calendar store. Do not reuse Google Calendar scopes, endpoints or calendar tables. |
| Connection model precedent | `dotnet/src/StoryForge.Calendar/CalendarStoreModels.cs` defines organization/user-owned connection records, status, vault reference, granted scopes, account label and version. `CalendarStore.ConnectionLifecycle.cs` enforces optimistic versions. | Use organization-owned email connections with status and optimistic versioning. Defer user-owned personal mailboxes in the first release. |
| Operations integration model and outbox | `dotnet/src/StoryForge.Operations/OperationsIntegrationModels.cs`, `OperationsStore.Schema.cs` (`integration_connections`, `integration_action_outbox`, `integration_action_exceptions`) and `OperationsIntegrationService.cs` implement organization connections, explicit grants, leases, retries, `unknown` outcomes and open exceptions. `OperationsOutboxDispatcher.cs` leases run-start outbox rows. `Web/Operations/OperationsIntegrationAdapters.cs` defines the closed adapter interface and webhook adapter. | Reuse the durable outbox, lease, idempotency, retry/backoff, unknown-outcome exception and mandatory audit discipline. Do not widen the closed Operations adapter catalogue or reuse its rule/endpoint grant tables for email. |
| Workflow run boundary | `Web/Workflows/IHostRunStarter.cs` exposes `StartForActorAsync(actor, command, requestId)`. It rebuilds the recorded actor, calls `WorkflowRunApi.StartAsync`, re-checks `workflow.execute` for a project and keeps package resolution, snapshots, attribution, idempotency and audit in the run-start path. | Use this boundary for inbound email triggers with a recorded service identity. Never let a mail sender or workflow package start a run directly or choose another actor. |
| Workflow approvals | `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs` defines `WorkflowApprovalRecord`; `WorkflowRunService.Decide` records one immutable approval per run step round; `Web/Workflows/WorkflowRunEndpoints.cs` exposes `POST /api/runs/{runId}/steps/{stepId}/decision` with the `approve` scope. | Reuse the immutable decision and content-bound review idea. Do not use a workflow step approval as an email send gate: email approval is its own host record bound to the exact draft version and content hash. |
| Webhook inbound mapping and trigger worker | `dotnet/src/StoryForge.Webhooks/WebhookInputMapping.cs` defines a closed mapping grammar of JSON Pointer into a request object or a scalar constant. `Web/Webhooks/WebhooksInboundReceiver.cs` verifies input, deduplicates and accepts a receipt and trigger in one transaction. `Web/Webhooks/WebhooksInboundTriggerWorker.cs` leases triggers, retries with backoff and calls `IHostRunStarter.StartForActorAsync`. | Reuse the closed mapping grammar, receipt/duplicate/conflict rules, trigger lease/retry loop and host run boundary. Do not add a public inbound email HTTP endpoint; email inbound polls the provider. |
| Project artifacts | `Web/Artifacts/ArtifactEndpoints.cs` exposes project artifact listings, version detail, content, decisions and revisions. `ProjectArtifactRecord` in `StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs` identifies a project-owned artifact version. | Draft attachments store project artifact references only. Check project access and artifact existence at draft save, approval and send. Never copy attachment bytes into `email.db`. |
| Operations business context | `StoryForge.Operations/OperationsModels.cs` and `OperationsWorkModels.cs` define `OperationRecord`, `WorkItemRecord` and `WorkItemDecisionRecord`; `OperationsStore.Decisions.cs` records human-only work item decisions. | Optional draft/provenance links may carry `operationId`, `workItemId`, `runId` and `stepId` as safe ids. Links never grant permission and never create or change Operations records automatically. |
| RBAC and route policy | `dotnet/src/StoryForge.App/Security/RbacCatalog.cs` defines stable permissions, including human-only `operations.integrations.manage`, `webhooks.manage` and `calendar.connections.manage`. `RbacAuthorization.*.cs` maps every route to a policy and `RbacAccess` enforces organization and project scope. | Add email permissions and explicit default-deny route policies. Keep all email permissions human-only in the first slice, with connection/secret management organization-scoped and send approval project-scoped. Cross-organization ids return 404. |
| Audit trail | `dotnet/src/StoryForge.App/Audit/AuditContract.cs` has closed categories including `credentials`, `operations`, `reporting`, `calendar` and `webhooks`. `CalendarAuditEvents` and `WebhooksAuditRecorder` use safe metadata allowlists and fail-closed mandatory audit. | Add one `email` category and safe email event definitions. Secret changes use `credentials`. Never put addresses, subjects, bodies, attachments, tokens or codes in audit. Post-handoff audit failure records a gap and never reverses an accepted send. |
| Backup, restore and purge | `Web/Settings/FullInstanceBackupService.cs` snapshots `runs.db`, `app.db`, `operations.db`, `reporting.db`, `calendar.db`, `webhooks.db`, `audit.db`, `inference.db` and `rate-limits.db`; its restore path validates and restores each snapshot. Vault files are included only in encrypted full-instance backups. | Add `email.db` to full-instance backup/restore, retention cleanup and organization purge. Partial host backup must not expose email drafts, recipients or connection data. Restore tests must cover `email.db`, missing vault entries, disabled/unverified restored connections, old-archive migration and reset-owner vault-before-rows ordering. |
| UI shell | `ui/src/components/shared/Layout.tsx` owns primary navigation; `/webhooks` and `/calendar` pages use accessible tabs, forms, permission-denied states and axe scans in browser E2E. | Add an `/email` page with scoped tabs and states. Update the navigation count and accessibility tests when the UI child lands. |

## 3. Boundary decision and provider choices

### 3.1 Options compared

| Option | Advantages | Why not chosen |
| --- | --- | --- |
| Extend the Operations integration catalogue | Existing connections, grants, vault, outbox, retries, audit and operations UI. | Operations adapters are intentionally closed and rule/endpoint specific. Email needs mailbox identity, OAuth consent, drafts, human approval, sent-message references and inbound polling. Widening the catalogue would couple unrelated business-action rules to mailbox lifecycle and privacy rules. |
| Extend platform webhooks | Existing inbound receiver, trigger mapping, trigger worker and signed-delivery history. | Webhooks authenticate external HTTP callers with shared HMAC secrets. Email inbound is a host-authenticated poll of a mailbox with provider tokens, message dedupe and a sender allowlist; webhooks also have no drafts, approval or mailbox model. |
| New `StoryForge.Email` host module plus provider adapters | Owns email state and privacy rules, reuses host vault, RBAC, audit, run boundary, artifact refs, mapping grammar, outbox and UI patterns. Keeps Operations and webhooks contracts unchanged. | More code than a thin adapter, but the smallest design that keeps provider quirks, consent and approval in one boundary. **Chosen.** |

### 3.2 Decision: a host module with explicit provider adapters

Create a new `dotnet/src/StoryForge.Email` module, a `StoryForge.App/Web/Email`
host surface and a separate `email.db`. The module owns:

- organization-owned connection records, status, verified capabilities and
  project grants;
- immutable draft versions, human approval records and send outbox;
- send exceptions, inbound bindings, cursors, receipts and trigger jobs;
- retention and purge rules.

The host composes provider adapters and reusable host services:

1. the managed runtime vault through admin-only routes;
2. the existing RBAC catalog and route map;
3. the existing audit contract with one additive `email` category;
4. `IHostRunStarter.StartForActorAsync` for inbound triggers;
5. project artifact checks for attachment references;
6. project and Operations record checks for optional business links;
7. the full-instance backup, restore, migration, old-archive, organization purge
   and reset-owner lifecycle.

No existing Operations table, Operations adapter kind, calendar table or
webhook table changes. `email.db` has no cross-database foreign keys.

### 3.3 Provider options compared

Provider facts below are current provider documentation at design time and can
change. The hosting operator and customer remain responsible for provider
accounts, terms, quotas and verification.

| Option | Role | Auth and consent | Cost and licensing | Least-privilege scope and review | System of record | First-slice boundary |
| --- | --- | --- | --- | --- | --- | --- |
| Local SMTP submission + IMAP polling | First live adapter (#1156). Operator-run or compatible mailbox server. | Connection secret holds mailbox username plus SMTP/IMAP passwords in the managed vault. TLS is mandatory. No OAuth and no public callback. | No vendor API fee and no StoryForge paid dependency. Operator needs an existing mail service/account; internet deliverability depends on operator DNS (`SPF`, `DKIM`, `DMARC`) and provider terms. | Credentials act only as the configured mailbox. The adapter tests TLS, login and mailbox identity; it does not send a test message during verify. Not a workaround for Gmail or Microsoft 365 accounts that disable basic auth/SMTP AUTH. | The SMTP/IMAP server owns the mailbox, Sent copy and inbound store. | Send plus bounded IMAP polling. Operators must allowlist SMTP/IMAP host:port pairs. Live inbox deliverability is external acceptance. |
| Gmail API (optional provider) | Optional outbound adapter first (#1157); inbound read is a separately gated capability for #1159. | Google OAuth 2.0 authorization code with PKCE and single-use state. Operator configures a Google Cloud project, consent screen, client ID, redirect URI and client secret from an environment variable. | Google Workspace API Standard Tier has no Google Cloud charge at baseline quotas; higher per-project limits require Scaled Tier/billing or an eligible internal-use exception. Sending limits include 500 recipients per message through the API, 2,000 messages/day per paid Workspace user (500 for trial) and consumer Gmail limits; limits can change. | Outbound-only uses `https://www.googleapis.com/auth/gmail.send` (sensitive; also on Google Workspace high-risk OAuth scope controls). Inbound read needs `gmail.readonly` (restricted) or `gmail.modify` (restricted) only if mailbox state changes are later required. Restricted scopes require Google verification and may require a CASA/security assessment; this is scope- and deployment-dependent. | Gmail mailbox. Sent items stay in Gmail. | Outbound Gmail send with `gmail.send`; no Gmail draft creation or mailbox mutation before approval. Inbound polling is disabled by default and requires the restricted-scope review path to be accepted. |
| Microsoft Graph / Outlook (optional provider) | Optional adapter after Gmail or in parallel (#1158); inbound read gated with #1159. | Microsoft Entra app registration, OAuth 2.0 authorization code with PKCE and single-use state. Use delegated `Mail.Send` for send and delegated `Mail.Read` for inbound polling. Reject application permissions in the first slice. Admin consent is tenant-policy-dependent: it is required for delegated `Mail.Read`/`Mail.ReadWrite` under Microsoft's recommended consent policy, and tenant policy can also require consent for `Mail.Send`. | A Microsoft 365/Exchange Online licensed mailbox is required for work/school tenants. Graph API has no separate StoryForge fee, but customer licensing, tenant admin approval and app review are prerequisites. Personal Outlook.com accounts are deferred. | Delegated only: `Mail.Send` sends as the signed-in user; `Mail.Read` allows bounded inbound reads. Do not request `Mail.Send.Shared`, `Mail.ReadWrite` or application `Mail.Send` ("send as any user") in the first slice. | Exchange Online mailbox. Sent items stay in Exchange Online. | Microsoft 365 work/school tenants with explicit tenant admin consent. Basic SMTP/IMAP auth is not used; Exchange Online basic auth is removed and SMTP AUTH is disabled by default. |

### 3.4 Decision: local SMTP/IMAP first, optional providers gated off

The local adapter is first because it needs no external developer program,
paid API or public callback and exercises the full draft/approval/send/inbound
path against deterministic fake servers. Before #1156 starts, select a
mail/MIME library (or a bounded implementation) and complete its licence and
SBOM review; record the fake-server strategy and revise the estimate from that
evidence. Gmail and Microsoft Graph adapters are implemented behind separate
disabled-by-default feature gates with operator configuration and named review
owners. Google or Microsoft live consent, verification, CASA, admin consent and
deliverability are external acceptance items; fake providers prove only the
local contract.

Google and Microsoft do not become a generic "SMTP with an app password"
option. Their API adapters are the supported path where the provider disables
basic auth or SMTP AUTH.

### 3.5 Decision: mailbox is the system of record

- The provider owns sent messages, threads, mailbox folders and delivery
  state after handoff.
- StoryForge owns the business draft, its immutable versions, the human
  approval decision and the send queue.
- StoryForge does not create a provider draft before approval. Creating a
  provider draft first would leave a sendable copy outside host approval and
  create two draft states to reconcile.
- After a send reaches a terminal state, the provider's Sent copy is
  canonical. StoryForge keeps the provider message/thread id only when the
  provider returns it, plus safe send metadata, for the retention window.
- Outbound sends record a host-only sent marker plus provider message id and
  RFC Message-ID when available. Inbound polling suppresses matching
  StoryForge-originated messages before mapping so a mailbox cannot trigger its
  own workflow.
- Inbound polling builds a normalized, bounded envelope in memory, maps only
  the selected fields and never stores raw MIME, full headers or attachment
  bytes. The bounded mapped input snapshot is stored in the trigger job until
  its retention purge, and mapped fields follow trigger and run retention.
- Optional draft references to `operationId`, `workItemId`, `runId` or `stepId`
  add business context only. They do not copy Operations or run records and do
  not change those modules.

## 4. Architecture and storage

### 4.1 Components

**Proposed module `StoryForge.Email`:**

- `EmailModels`, `EmailEnums`, `EmailIds`, `EmailLimits`,
  `EmailValidation` and `EmailRetention`;
- `EmailStore` with schema/migrations and focused partials for connections,
  grants, drafts, approvals, outbox, exceptions, inbound bindings, cursors,
  receipts and triggers;
- `EmailSecretReferences` for the canonical
  `vault://email/{organizationId}/{connectionId}` reference;
- `EmailDraftService`, `EmailApprovalService`, `EmailSendService`;
- `EmailInboundMapping` using the same closed JSON Pointer/constant grammar as
  `WebhookInputMapping`;
- deterministic fake provider for contract and fault tests.

**Proposed host layer `StoryForge.App/Web/Email`:**

- `EmailProviderContracts` (`IEmailProvider`, capability flags, request and
  result records, typed definite/retryable/unknown failures);
- `LocalSmtpImapEmailProvider`, `GmailEmailProvider`,
  `MicrosoftGraphEmailProvider` and corresponding fakes;
- `RuntimeEmailSecretVault`, `EmailConnectionRuntime`,
  `EmailOAuthStateStore`, `EmailGoogleOptions`, `EmailMicrosoftOptions`;
- `EmailSendDispatcher` and background loops; `EmailInboundWorker` and
  `EmailInboundTriggerWorker`;
- `EmailEndpoints.*`, DTOs, problems and `EmailAuditRecorder`.

**Proposed UI:** `/email` page with **Connections**, **Drafts**, **Sends** and
**Inbound** tabs. Child issues share the page and add only their tab or
provider controls; no child adds a second navigation model.

### 4.2 Proposed `email.db` tables

All rows are organization-scoped. Ids are opaque prefixed ids. Timestamps are
UTC ISO 8601. No table stores a raw secret, OAuth code, token, raw MIME message
or attachment bytes.

| Table | Purpose and key fields |
| --- | --- |
| `email_connections` | `organization_id`, `connection_id`, `name`, `provider_kind` (`local_smtp_imap`, `gmail`, `microsoft_graph`), `status` (`pending`, `active`, `needs_reauth`, `disabled`, `revoked`), `authorizer_user_id`, `secret_reference`, safe `config_json` (host, port, TLS mode, from address/name, folder, tenant id, etc.), `granted_scopes_json`, `capabilities_json`, `account_label`, `verified_at`, `last_error_code`, `last_verified_at`, `version`, timestamps, `revoked_at`. Unique `(organization_id, name)`. |
| `email_connection_grants` | `organization_id`, `grant_id`, `connection_id`, `project_id`, `operations_json` (`draft`, `send`, `inbound`), `status` (`active`, `revoked`), `version`, timestamps. Unique active grant per connection and project. Grants are explicit; no implicit all-project grant. |
| `email_drafts` | `organization_id`, `draft_id`, `project_id` **NOT NULL** in the first slice, `connection_id`, `run_id` nullable, `step_id` nullable, `operation_id` nullable, `work_item_id` nullable, `status`, `current_version`, `current_content_hash`, `version`, timestamps, `expires_at`. Statuses: `draft`, `pending_approval`, `approved`, `queued`, `sending`, `sent`, `failed`, `rejected`, `cancelled`, `expired`, `unknown`. A draft cannot be organization-scoped without a separately approved organization authorization model. |
| `email_draft_versions` | Immutable snapshot: `organization_id`, `draft_id`, `draft_version`, `subject`, `body_text` only (plain text; HTML rejected in the first slice), `recipients_json` (from is derived from connection), `attachments_json` (project artifact refs), `content_hash`, `created_by_user_id` (the human creator or recorded human actor), `created_by_service_identity_id` nullable (host-mediated origin), `created_at`. Unique `(organization_id, draft_id, draft_version)`. |
| `email_draft_approvals` | Immutable human decision: `organization_id`, `approval_id`, `draft_id`, `draft_version`, `content_hash`, `decision` (`approved`, `rejected`), `actor_user_id`, bounded `note`, `decided_at`. Unique decision per draft version. No service or agent actor is accepted. The approver must be an active human with `email.send` on the project and must not be the recorded human draft creator. |
| `email_send_outbox` | `organization_id`, `send_id`, `draft_id`, `draft_version`, `content_hash`, `connection_id`, `idempotency_key`, `status` (`pending`, `dispatching`, `succeeded`, `failed`, `unknown`), `handoff_phase` (`none`, `handoff_started`, `provider_accepted`, `provider_rejected`), `handoff_started_at` nullable, `attempts`, `timeout_seconds`, `lease_owner`, `lease_expires_at`, `next_attempt_at`, `last_error_code`, `last_error`, `provider_message_id`, `provider_thread_id`, `rfc_message_id`, `sent_marker` (host-only opaque marker), `accepted_at`, timestamps, `completed_at`. Unique `(organization_id, connection_id, idempotency_key)`. |
| `email_send_exceptions` | `organization_id`, `exception_id`, `send_id`, `connection_id`, `status` (`open`, `resolved`), `reason_code`, safe `detail`, bounded `resolution_note`, `resolved_by_user_id`, timestamps, `resolved_at`. At most one open exception per send. Audit-gap exceptions are non-retryable and never reopen a provider-accepted send. |
| `email_inbound_bindings` | `organization_id`, `binding_id`, `connection_id`, `name`, `project_id`, `workflow_id`, `workflow_version`, `service_identity_id`, `mapping_json`, `sender_allowlist_json` (addresses or domains), `sender_auth_policy` (required provider/relay authentication evidence), `max_message_bytes`, `max_messages_per_poll`, `processing_interval_seconds`, `status` (`active`, `disabled`), `version`, timestamps. Unique `(organization_id, name)`. A partial unique index allows only one `active` binding per `(organization_id, connection_id)` in the first slice. |
| `email_inbound_cursors` | `organization_id`, `binding_id`, `connection_id`, `mailbox_key` (folder or provider scope), provider cursor/checkpoint JSON (IMAP includes folder and `UIDVALIDITY`), `last_poll_at`, `last_success_at`, `last_error_code`, `version`, timestamps. One cursor per active binding/connection and mailbox scope. |
| `email_inbound_receipts` | `organization_id`, `receipt_id`, `connection_id`, `binding_id`, `mailbox_key`, `provider_message_id` (IMAP canonical identity `imap:{folder}:{uidvalidity}:{uid}`), `rfc_message_id` nullable, `payload_hash`, `sender_auth_result` (`pass`, `fail`, `unavailable`), `sender_auth_evidence` (safe code/mechanism only), `status` (`accepted`, `duplicate`, `rejected`, `quarantined`), `reason_code`, `trigger_id` nullable, `reviewed_by_user_id` nullable, `reviewed_at` nullable, `received_at`, `expires_at`. Dedupe keys: `(connection_id, mailbox_key, provider_message_id)` and, when present, `(connection_id, rfc_message_id, payload_hash)`; a same identity with a different hash is rejected as `event.conflict`. Failures of sender authentication are `quarantined`, not accepted triggers. |
| `email_trigger_jobs` | `organization_id`, `trigger_id`, `receipt_id`, `binding_id`, `project_id`, `workflow_id`, `workflow_version`, `service_identity_id`, `request_key`, bounded `mapped_inputs_json` (the mapped trigger snapshot needed for retry, purged with the trigger), `status` (`pending`, `dispatching`, `succeeded`, `failed`), `attempts`, `lease_owner`, `lease_expires_at`, `next_attempt_at`, `run_id` nullable, `last_error_code`, `last_error`, timestamps, `completed_at`, `expires_at`. Unique `request_key`. |
| `email_idempotency` | Required module-local durable request replay records keyed by organization, route and `Idempotency-Key`, with request fingerprint, replay/conflict handling, retention and purge. It is not optional; every write route that creates or changes drafts, approvals, sends, bindings, triggers or connection metadata uses it. |

### 4.3 Transactions and cross-store consistency

- Draft save, submit, approve/reject, send queue insertion, exception creation
  and trigger/receipt acceptance are single immediate SQLite transactions.
- Approval is all-or-nothing: preflight audit, verify the latest version and
  content hash, verify the approver is an active human with `email.send` on
  the project, verify the approver is not the recorded human draft creator,
  verify active connection and project grant, verify attachment references,
  insert the immutable approval and one outbox row, then record mandatory
  audit. A failed audit or DB step leaves no approval or send row.
- Secret storage happens through the runtime vault before the connection is
  marked active. A DB failure restores or removes the previous vault value.
  Secret rotation with a stale ETag changes neither the vault nor the row.
- The host re-checks the connection, project grant, project status, active
  approver and their `email.send` permission, published workflow package and
  service identity at dispatch/trigger time, not only at creation. A later
  disable, revoke, scope loss, approver departure or permission removal fails
  the queued work visibly before handoff.
- Cross-store ids are validated through host ports. A draft link to a project,
  artifact, run, operation or work item must belong to the active organization
  and be visible to the actor at save, approval and send. A missing or
  cross-organization link returns a safe not-found or validation failure.
- The host never reads `email.db` directly from Operations, Calendar,
  Reporting or workflows. Host ports supply validation and dispatch.

### 4.4 Vault, backup, restore and organization lifecycle

- **Vault reference:** `vault://email/{organizationId}/{connectionId}`.
  Runtime entry: `connection-email-<sha256(organizationId/connectionId)>`,
  added to `src/inference/storage/connections.py` as a scoped secret service.
- **Runtime routes:** admin-only `GET` status, `PUT` set/rotate/remove,
  and `POST .../secret/resolve` for the trusted host only. Responses return
  non-secret status (`secretSet`, `removed`, `restartRequired`, `warning`) or
  the bundle only on resolve. No host API route resolves or returns a secret.
- **Bundles:** versioned JSON in the vault. Local bundle contains username and
  SMTP/IMAP passwords (or one password when shared); OAuth bundle contains
  access token, refresh token when present, expiry and granted scopes. Values
  are never returned to the browser after OAuth exchange; local secret entry
  is write-only and cleared after save.
- **No fallback:** email connections have no environment or plaintext
  fallback. Missing, corrupt, mismatched-organization or unavailable vault
  fails closed with a safe vault-unavailable error.
- **Rotation:** OAuth refresh writes a new bundle when the provider returns a
  new refresh token; a vault failure marks `needs_reauth` or fails the send
  visibly. Local secret rotation updates the vault and clears verification
  until the connection is verified again. Removing a secret disables future
  sends and polls.
- **Full-instance backup:** add `email.db` to
  `FullInstanceBackupService.SnapshotDatabases` and restore validation. The
  encrypted full backup includes the vault files. Restore validates the
  schema version and leaves every restored connection `disabled` and
  unverified until an operator explicitly verifies it; a missing vault entry
  shows a safe unavailable/reauth state. Restore never silently enables a
  connection or sends queued work.
- **Partial host backup:** must not contain email drafts, recipients,
  inbound receipts, mapped inputs, sends or connection rows. Document the
  exclusion and test it.
- **Migration and old archives:** `email.db` migrations are append-only and
  forward-only. Restoring an older archive creates the current schema through
  explicit migration steps; an archive with no `email.db` restores an empty
  current database. Unknown or newer schema versions are rejected safely.
- **Organization purge and host reset:** remove organization vault entries
  first, then delete organization rows from `email.db` in dependency order
  and clear cached OAuth state, idempotency and cleanup state. If vault removal
  fails, abort before row deletion and report a safe error. `--reset-owner`
  follows the same vault-before-rows order. Retention cleanup never deletes an
  open send exception before its send is gone; resolved exceptions follow the
  retention window below.
- **Service lifetime and single-host limit:** OAuth state, write idempotency
  coordination and background workers are single-host in the first slice.
  They are not a shared-state or multi-instance/SaaS design. A future
  multi-instance deployment needs shared OAuth state, durable coordination
  and worker leadership; do not claim that support before it is built and
  verified.
- **Cleanup loop:** retention cleanup, 24-hour approval expiry and expired
  idempotency/trigger purges run in the existing host startup/periodic loop
  with bounded batches, per-organization audit/safe diagnostics and the same
  retention rules as §10.2. No separate scheduler is introduced.

## 5. Connection, consent and verification contracts

### 5.1 Connection lifecycle

1. A human with `email.connections.manage` creates a connection with a safe
   name and provider config. It starts in `pending`.
2. For local SMTP/IMAP, the human enters the write-only credential bundle.
   For Gmail or Microsoft Graph, the human starts OAuth and completes provider
   consent on the provider page.
3. The host verifies the connection using only safe checks:
   - local: TCP/TLS connection, certificate validation, SMTP EHLO/AUTH and
     IMAP login/select capability check; no test email is sent;
   - Gmail: token exchange and profile/scope check; no message is read or
     sent;
   - Graph: token exchange, delegated identity and granted-scope check; no
     mailbox content is read or sent.
4. A successful verification stores non-secret capabilities, `accountLabel`
   (the mailbox address or provider label shown to the operator) and
   `verifiedAt`, and moves the connection to `active`. Failure stays `pending`
   or moves to `needs_reauth`, with a safe error code.
5. A human with manage permission grants explicit project operations
   (`draft`, `send`, `inbound`). A disabled or revoked connection, or a project
   without an active grant, cannot be used.

### 5.2 OAuth start, callback and consent

- Host configuration is disabled by default:
  `StoryForge:Email:Google` and `StoryForge:Email:Microsoft` hold only
  non-secret values (`Enabled`, `ClientId`, `RedirectUri`, `TenantId` for
  Microsoft, fixed HTTPS provider endpoints and named review owners). Client
  secrets come only from
  `STORYFORGE_EMAIL_GOOGLE_CLIENT_SECRET` or
  `STORYFORGE_EMAIL_MICROSOFT_CLIENT_SECRET`; putting a client secret in a
  configuration file is rejected, matching the Calendar pattern.
- `POST /api/email/connections/{provider}/start` requires an authenticated
  human with `email.connections.manage`, a CSRF token in Network mode and an
  allowlisted internal return route. It issues single-use PKCE S256 state
  using a new email-specific state record bound to the user, organization,
  provider, redirect URI and return route. State expires after 10 minutes.
- The callback requires the same signed-in user and organization, checks the
  stored provider and redirect URI, and consumes state atomically in one
  step. A denied consent, invalid/expired/replayed state or mismatched
  user/organization/provider/redirect creates no connection and returns a
  safe error. The first slice uses a single-process state store; it does not
  claim shared-state or multi-instance OAuth support. A future shared-state
  store needs atomic consume across hosts.
- The host requests only the configured scope set. The granted scopes must
  equal the approved set exactly; extra or missing scopes are rejected
  (`email.oauth.scope-not-approved`). Outbound-only Gmail and Microsoft
  connections do not request read scopes. Enabling inbound later is a new
  consent action, not a silent scope upgrade.
- Consent text names the mailbox, the provider, the allowed actions and the
  disconnect effect. Google verification/CASA is scope- and deployment-
  dependent; Microsoft admin consent is tenant-policy-dependent (and can be
  required for the requested delegated scopes). The UI states when a
  tenant/admin or verification path is needed and never claims live approval
  that is not present.
- Tokens are exchanged server-side, stored in the vault, and never placed in
  a URL, browser storage, log, audit event, API response or error detail.

### 5.3 Disconnect, reauth and local host allowlist

- Removing or revoking a connection attempts provider revocation when the
  provider supports it, removes the vault secret, marks the connection
  `revoked` and fails pending sends/triggers with safe reason codes. Existing
  history remains until retention.
- A provider `401`/invalid grant moves the connection to `needs_reauth`;
  queued work fails with `connection.needs_reauth` until a human reconnects.
  The host never retries with a stale token indefinitely.
- Local SMTP/IMAP hosts are restricted by an operator allowlist of exact
  host:port entries (`StoryForge:Email:LocalHosts`) with mandatory TLS
  (implicit TLS on 465/993 or STARTTLS on 587/143). No wildcard host, no
  unencrypted fallback, no re-resolution bypass and no user-supplied arbitrary
  port outside the allowlist. The adapter resolves and pins the connection for
  each attempt, refuses certificate errors and blocks loopback/link-local/
  metadata addresses unless the operator explicitly allowed that exact host.
  Gmail and Graph use fixed provider HTTPS endpoints and do not use the local
  host allowlist.

## 6. Drafts, mandatory human approval and audited send queue

### 6.1 Draft versions and editable fields

A draft is a bounded, structured message, not raw MIME:

- `projectId` is required. Every draft is project-scoped in the first slice;
  organization-wide drafts need a separately approved organization
  authorization model;
- `connectionId` must be active, verified and granted for `draft` (and `send`
  when later approved) on the draft's project;
- sender is derived from the connection identity; a caller cannot set an
  arbitrary `From` or envelope sender;
- `to`, `cc` and `bcc` are validated addresses with bounded counts; total
  recipients are capped at 50;
- subject is 1–200 characters with no CR/LF; plain text body is required and
  capped at 64 KiB UTF-8. HTML is rejected in the first slice: the API and
  schema have no `body_html` field until an approved sanitizer dependency and
  tests exist;
- attachment filenames and display names reject control characters, CR/LF,
  path separators and overlong values. The adapter encodes MIME headers and
  filenames with standard RFC 2047/2231 encoding and never passes a filename
  into a shell, filesystem path or header without encoding;
- attachments are 0–5 project artifact references with project id, artifact
  id, version, filename, media type and byte length; total attachment bytes
  are capped at 15 MiB and only an allowlisted media set is accepted; content
  is read through the existing artifact store at send time and must still be
  accessible and within limit;
- optional context links are project id, run id, step id, operation id and
  work item id; they must be safe ids in the same organization and visible to
  the actor;
- no custom SMTP headers from callers, no raw MIME parts, no remote content
  fetch and no secret fields. The host alone adds the outbound sent marker
  header used for loop suppression.

Every edit creates a new immutable `email_draft_versions` row. A change to
recipients, subject, body, connection, attachments or context increments the
draft version and content hash. `content_hash` covers the canonical
connection id, sender identity, recipients, subject, bodies, attachment
references with hashes and context fields. Editing invalidates any pending or
approved state.

### 6.2 Host-mediated draft creation

Drafts can be created through the human API or through a host-mediated service
boundary (`EmailDraftService.CreateForActorAsync`) that records a run id,
step id, project id and recorded human actor. A workflow package never
receives a mail credential or provider client; it can only reach a future host
step that calls this boundary with a named connection id and project id. The
host checks the recorded human actor's `email.write` permission, active
project grant, connection status and artifact access. Service and agent
identities cannot create drafts directly in this first slice, and the recorded
human creator cannot later approve the same draft.

The actual declarative workflow step type is outside the #1154–#1159
breakdown. It can be added later without changing the draft schema because
this boundary and provenance fields are defined now. No child issue in this
spike adds a workflow step to packages.

### 6.3 Mandatory human approval

**Decision:** every send needs an explicit approval by an active human user
with `email.send` on the draft's project in the active organization. Service
identities, agents and workflow actors cannot approve, even when automation
created the draft. The draft's recorded human creator cannot approve their own
draft in the first slice. A different active human with `email.send` must
approve it; a draft created by a workflow service identity still needs an
active human approver.

- `POST /api/email/drafts/{draftId}/submit` moves a project-scoped draft to
  `pending_approval` and freezes the current version for review.
- `POST /api/email/drafts/{draftId}/approve` requires `If-Match` with the
  draft version and `Idempotency-Key`, verifies `current_version`,
  `current_content_hash`, active human approver, approver `email.send` on the
  project, approver != recorded human creator, connection state, project grant
  and attachment access, records one immutable approval bound to that
  version/hash and queues one send row. The approval and queue row are one
  transaction. An approval attempt by the draft creator is denied with
  `email.draft.self_approval_forbidden`.
- A rejection records the immutable decision, sets `rejected`, and queues
  nothing. A later edit needs a new version and a new approval.
- Approval expires after 24 hours if the send has not been dispatched. An
  expired queued approval consumes that draft version and fails the send to
  `cancelled` with `approval.expired`; the draft must create a new immutable
  draft version and obtain a fresh approval. An expired decision is never
  reused for the same version. The human can cancel a queued draft before
  dispatch; cancellation also consumes the version for sending and requires a
  new version for a later try. A dispatching send cannot be cancelled
  reliably and becomes `unknown` if its outcome cannot be confirmed.
- Dispatch rechecks that the approving human is still active and still holds
  `email.send` on the project. If that check fails, the send fails before
  handoff with a safe `approval.approver_unauthorized` code; it is not sent
  under a stale approval.
- The UI shows the exact sender, all recipients, subject, attachment names and
  sizes, content hash prefix and the warning that handing a message to the
  provider cannot recall it. The approval control is unavailable to the
  recorded creator and says that a different human must approve.

### 6.4 Send outbox, retry and unknown outcome

- Approval inserts one `email_send_outbox` row with deterministic
  `idempotency_key = email-send:{draftId}:{draftVersion}:{contentHash}`.
  Unique key plus lease prevents duplicate dispatch from two workers. The host
  generates an opaque `sent_marker` before handoff and adds it as a host-only
  header; the marker is not a secret and is never supplied by the caller.
- Worker lease is 2 minutes; one attempt timeout is 30 seconds. A send gets at
  most 5 attempts with exponential backoff starting at 30 seconds, doubling
  and capped at 15 minutes, or the provider's bounded `Retry-After` when
  larger.
- **Handoff checkpoint:** before any SMTP DATA or provider send request, the
  worker persists `handoff_phase = handoff_started` and `handoff_started_at`.
  It then records `provider_accepted` or `provider_rejected` from the adapter
  result. Only rows with `handoff_phase = none` may be retried or leased again.
  If a `dispatching` lease expires after possible handoff — while
  `handoff_phase = handoff_started`, or when the row `status` is already
  `unknown` — the row becomes or stays `unknown` and opens one exception; it is
  never auto-retried. `unknown` is a send `status`, not a `handoff_phase`
  value. Crash tests cover crash before handoff,
  after handoff start, after provider acceptance and after audit failure.
- **Safe retry conditions** are failures before the message is handed to the
  provider (`handoff_phase = none`): unavailable vault before auth,
  connection/DNS/TLS failure before
  SMTP DATA or provider send request, provider `429` rate limit, or a definite
  transient provider rejection that the adapter classifies as not accepted.
  The adapter maps every failure to one typed result; it never retries inside
  the adapter.
- **Definite failure conditions** include disabled/revoked/reauth connection,
  missing grant, invalid recipient/body/attachment, provider `400`/`401`/
  `403` validation or scope failure and mailbox over quota. `401`/scope loss
  moves the connection to `needs_reauth`. Failed rows are visible with a safe
  error code and text.
- **Unknown outcome:** a timeout, dropped connection, lease expiry after
  handoff start or ambiguous provider response after the message was handed
  off marks the send `unknown` and opens one `email_send_exceptions` row.
  Neither automatic retry nor a manual retry endpoint may replay an `unknown`
  send. A human with `email.send` resolves the exception with a bounded note;
  resolution closes the exception only. To send again, a human copies the
  draft to a new version and approves a new send with a new idempotency key.
- **Post-handoff audit failure:** a provider-accepted send stays `succeeded`
  (or keeps its recorded outcome) if background audit fails. The host records
  an audit-gap diagnostic and a non-retryable exception; it never resets the
  send to `pending`, `failed` or `unknown` and never retries because audit
  failed. Pre-handoff audit failure may keep the row pending/failed before any
  handoff. This is not the webhook delivery rollback pattern.
- **Loop suppression data:** on acceptance, the host records
  `provider_message_id`, `provider_thread_id` when returned, `rfc_message_id`
  when available and the `sent_marker`. Inbound polling uses these values to
  suppress StoryForge-originated messages before mapping (§7.4).
- Manual retry is limited to a `failed` send after the cause is fixed and
  within 7 days after the send entered `failed` (§10.2). It requires an active
  human with `email.send` on the project and is refused if the row ever left
  `handoff_phase = none` or if the approver is no longer active/authorized. It
  keeps the same send id and idempotency key and resets the attempt cycle. The
  approval bound to the exact draft version and content hash remains valid for
  this retry only inside the window and only while the approver remains
  active with `email.send`; no new approval is needed inside the window. The
  24-hour approval expiry in §6.3 applies only to a queued send that was never
  dispatched. After the 7-day window the draft content is purged and retry is
  refused with `email.send.retry_expired`; the human must create and approve a
  new draft version.
- Provider idempotency keys are used only where a provider documents and
  supports them. Gmail send and SMTP submission are treated as non-idempotent;
  the host never claims an at-most-once guarantee after handoff.

### 6.5 Audit

Every email mutation uses mandatory audit under the new `email` category, with
`credentials` for secret changes. Events include:

- `email.connection.created`, `email.connection.changed`,
  `email.connection.verified`, `email.connection.connected`,
  `email.connection.disconnected`;
- `email.secret.updated` (category `credentials`, set/rotated/removed only);
- `email.draft.created`, `email.draft.changed`, `email.draft.submitted`,
  `email.draft.approved`, `email.draft.rejected`, `email.draft.cancelled`;
- `email.send.queued`, `email.send.succeeded`, `email.send.failed`,
  `email.send.unknown`, `email.send.retried`, `email.send.audit_gap`,
  `email.send_exception.resolved`;
- `email.inbound_binding.changed`, `email.inbound.receipt.accepted`,
  `email.inbound.receipt.duplicate`, `email.inbound.receipt.rejected`,
  `email.inbound.receipt.quarantined`, `email.inbound.receipt.released`,
  `email.inbound.receipt.release_rejected`, `email.trigger.started`,
  `email.trigger.failed`, `email.trigger.retried`, `email.cleanup.completed`.

Safe metadata allows ids, status, versions, counts, byte sizes, timestamps,
attempt counts, reason codes and booleans. It never allows email addresses,
display names, subjects, bodies, headers, attachment names or bytes, OAuth
codes, tokens, vault values, SMTP/IMAP host credentials or free text. Audit
preflight failure blocks the mutation before handoff. After provider
acceptance, background audit failure records `email.send.audit_gap` and a
non-retryable exception; it keeps the accepted send state and never sends
again. A post-start trigger audit failure records the gap visibly and never
replays the run.

## 7. Inbound email ingestion and workflow triggers

### 7.1 Decision: poll only in the first release

The first release has no public inbound email HTTP route and no Gmail Pub/Sub
or Microsoft Graph change-notification subscription. A host worker polls an
active connection with an enabled binding:

- local SMTP/IMAP: IMAP polling with TLS, mailbox/folder and provider cursor
  (`UIDVALIDITY`/UID checkpoint);
- Gmail API: `messages.list`/bounded history polling with the approved
  read-only scope;
- Microsoft Graph: bounded message delta or filtered polling with delegated
  `Mail.Read`.

Poll interval is 60–3600 seconds per binding; each poll reads at most 50
messages. Provider push notifications need a public HTTPS endpoint, extra
provider setup and a new external verification path; they are a reopen
condition, not a child scope.

### 7.2 Inbound binding contract

A human with `email.connections.manage` creates an inbound binding with:

- active organization connection and active project grant for `inbound`;
- active project, published workflow id/version and active service identity
  in the same organization with current project `workflow.execute`;
- **one active ingestion binding per mailbox in the first slice.** A partial
  unique index enforces one active binding per organization and connection;
  a second active binding on the same mailbox is rejected. Per-binding
  multi-consumer ingestion is a later design;
- an explicit sender allowlist (addresses and/or domains, 1–50 entries). The
  allowlist is a routing restriction, not sender authentication. An email
  whose sender does not match is recorded as a rejected receipt
  (`sender.not_allowed`) and never triggers a run;
- a required sender-authentication policy (`sender_auth_policy`) with
  authenticated provider/relay evidence. For Gmail/Graph, the provider's
  authenticated identity and available authentication results are used. For
  a local IMAP server, the binding requires a trusted relay that records
  SPF/DKIM/DMARC (or equivalent) results aligned with the `From` identity. If
  sender authenticity cannot be established to the required standard—missing
  evidence, `fail`, `temperror`/`permerror`, or ambiguous alignment—the
  message is recorded as `quarantined`, not accepted, and never triggers an
  automated workflow. A human with `email.connections.manage` reviews it in
  the provider mailbox and explicitly releases (re-fetching the bounded
  message, re-running allowlist and mapping checks, and recording an explicit
  human override with a bounded reason when authentication failed or is
  unavailable) or rejects it. An allowlist match or missing authentication
  evidence alone never releases quarantine; automated workflows never release
  or trigger a quarantined message;
- a closed input mapping and safety limits: `maxMessageBytes` 256–1048576
  (default 262144), `maxMessagesPerPoll` 1–50 (default 50), interval
  60–3600 seconds (default 300). Mapping is data-only: no templating,
  expression, command, header injection or executable content. A mapped
  sender, subject or body is always untrusted data for the workflow; it cannot
  become an instruction to the host or override workflow/package policy.

Changing the workflow, mapping, allowlist, authentication policy or connection
increments the binding version. Running triggers keep the binding snapshot
they were accepted under. Bindings never accept a workflow package path, raw
query, script or secret. One cursor and one dedupe scope belong to the active
binding/connection; IMAP identity is `imap:{folder}:{uidvalidity}:{uid}`.

### 7.3 Normalized envelope and mapping

A provider adapter parses one message inside memory bounds and produces a
bounded JSON envelope:

```json
{
  "from": { "address": "sender@example.com", "name": "Sender" },
  "to": [{ "address": "inbox@example.com", "name": "Inbox" }],
  "cc": [],
  "subject": "Request title",
  "text": "Plain text body",
  "htmlText": "Bounded text extracted from HTML",
  "messageId": "<rfc-message-id>",
  "inReplyTo": null,
  "references": [],
  "receivedAt": "2026-12-27T12:00:00Z",
  "senderAuth": { "result": "pass", "evidence": "trusted_relay" },
  "attachmentCount": 0,
  "totalAttachmentBytes": 0
}
```

Headers are mapped only from an allowlist (`From`, `To`, `Cc`, `Subject`,
`Message-ID`, `In-Reply-To`, `References`, `Date`). The host-only sent marker
and sender-authentication evidence are checked before mapping and are not
workflow-mappable fields. Attachment bytes are never downloaded into
StoryForge; attachment metadata may include count and total bytes only. HTML
is converted to bounded text with scripts, forms, remote images and active
content removed; HTML-only messages still require the same sender-
authentication standard and quarantine rule.

**Provider-safe fetch bounds:** the adapter checks size and structure before
body download where the provider supports it. Local IMAP uses RFC822.SIZE and
BODYSTRUCTURE to reject oversize or over-part messages and fetches only
allowed text parts; Gmail/Graph select metadata and allowed body parts and
reject oversize messages before fetching content. No adapter downloads
attachment bodies. Malformed MIME, oversized attachments, too many parts and
text over the byte bound are rejected or quarantined safely before mapping;
tests cover each case.

The mapping uses the same closed grammar as `WebhookInputMapping`: each
declared workflow input is either a JSON Pointer into the envelope (maximum
256 characters and 8 segments) or a scalar constant (string maximum 512
characters, number or boolean). No expression, header name, URL fetch or
attachment path is allowed. Required inputs must resolve; optional inputs may
be omitted; the mapped JSON is capped at 16,384 UTF-8 bytes and validated
against the published workflow input models before acceptance, exactly as an
inbound webhook trigger is validated.

### 7.4 Poll, dedupe, receipt and retry

1. The worker requires audit availability and a healthy active connection
   secret. Vault failure records no accepted receipt and leaves the cursor
   unchanged; the next poll retries.
2. It reads a bounded batch from the provider checkpoint using the safe fetch
   bounds in §7.3. Before mapping, the host suppresses StoryForge-originated
   mail: a matching host `sent_marker`, stored provider message id/thread id or
   stored RFC `Message-ID` is recorded as a suppressed receipt (safe reason
   `loop.self_sent`) and creates no trigger. The marker can be stripped by
   forwarding or some aliases; the identity check is best-effort and the
   forwarding/alias limit is explicit. Loop tests cover Sent-folder polling,
   Gmail/Graph list results, self-addressed mail and marker-stripped forwards.
3. The worker checks sender authentication evidence against the binding
   policy and the allowlist. Allowlist mismatch is a rejected `sender.not_allowed`
   receipt. An allowlisted sender whose authentication is missing, failed or
   not aligned is a `quarantined` receipt with safe evidence code and no
   trigger. A human with `email.connections.manage` reviews quarantine in the
   provider mailbox, then explicitly releases or rejects it; release re-fetches
   the bounded message by provider identity, re-runs allowlist and mapping
   validation, requires an explicit human override with a bounded reason when
   sender authentication failed or was unavailable, and records the override
   in audit. A quarantined message never releases or triggers automatically.
4. For a candidate message the worker computes a payload hash (without storing
   raw payload) and canonical dedupe identity: connection, mailbox key and
   `provider_message_id` (IMAP `imap:{folder}:{uidvalidity}:{uid}`), plus RFC
   `Message-ID` when present. A duplicate with the same hash returns/updates a
   duplicate receipt and creates no second trigger. The same identity with a
   different hash is a rejected `event.conflict` receipt.
5. An accepted message records the receipt, pending trigger **with its bounded
   `mapped_inputs_json` snapshot** and the cursor advance in one transaction.
   A crash replays safely and a rejected/quarantined permanent message cannot
   block the mailbox. A trigger retry reads only the stored mapped snapshot and
   never re-reads or re-parses raw mail.
6. `EmailInboundTriggerWorker` leases pending triggers and calls
   `IHostRunStarter.StartForActorAsync` with the recorded service identity and
   deterministic `request_key` derived from the binding and provider message
   identity. It re-checks active binding, connection, project, published
   package, service identity permission and mapped-input validation before
   each attempt. It retries at most 5 attempts with the same
   30-second-to-15-minute backoff; a definite failure becomes `failed` and is
   visible with a safe error code.
7. A human with `email.connections.manage` or `email.write` may retry a
   `failed` trigger after correcting the cause. A successful trigger links to
   its run. Retrying resets attempts for the same trigger and request key; the
   host run idempotency returns the same run when it already exists.
8. Binding disable, connection disable/revoke, project archive, quarantine or
   permission loss stops future triggers and fails pending work visibly with
   `endpoint.disabled`/`connection.disabled`/`trigger.unavailable` reason
   codes. No inbound message starts a run under a caller user identity, and no
   untrusted inbound content becomes executable instructions or changes
   workflow/package policy.

### 7.5 Retention and no duplication of mailbox state

Raw MIME content exists only in worker memory during parse and mapping.
Persisted state is limited to receipt metadata, hashes, safe ids, sender-
authentication evidence codes, quarantine status, trigger status, error codes,
timestamps, cursor checkpoint and the bounded `mapped_inputs_json` snapshot
needed to start or retry the run. Mapped subject/body fields can persist in
that trigger row and in the run snapshot; they follow trigger/run retention
and are purged with the trigger. If body mapping is not acceptable, the
binding may map only metadata fields, and the mapped JSON is always bounded.
Quarantine keeps only safe receipt metadata, not raw MIME or body content; the
human reviews the message in the provider mailbox. A trigger retry never
re-reads or re-parses raw mail.

## 8. Permissions, audit, API and UI

### 8.1 Proposed RBAC

Add stable permissions to `RbacCatalog` and explicit route policies. All email
permissions are human-only in the first slice: service and agent tokens never
hold them. Project-scoped permissions are checked against the project's
organization roles plus project roles; organization-scoped permissions are
checked against organization assignments only.

| Permission | Route scope | Owner | Administrator | Manager | Contributor | Viewer | Service/agent | Purpose |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `email.read` | Organization for overview/connections; project for drafts, sends, receipts and triggers | yes | yes | yes | yes | yes | denied | Read safe connection metadata and project-scoped draft/send/inbound records with project visibility. |
| `email.write` | Project | yes | yes | yes | yes | no | denied | Create/edit/submit a project draft; cancel own draft before approval; retry a failed inbound trigger with `email.connections.manage`; mapping is data only. |
| `email.send` | Project | yes | yes | yes | no | no | denied | Approve/reject a draft (not own draft), cancel a queued send before handoff, retry a failed send inside 7 days, resolve an unknown exception. |
| `email.connections.manage` | Organization | yes | yes | no | no | no | denied | Create/verify/edit/disable/revoke connections; OAuth; secrets; project grants; inbound bindings; quarantine release/reject; administration. |

**Exact action matrix:** draft creation/edit/submit requires `email.write` on
the project plus an active project `draft` grant; approval/rejection requires
`email.send` on the project, an active project `send` grant, active human
status and `actor_user_id` different from the recorded human draft creator;
queued send cancellation requires `email.send`; failed send retry requires
`email.send` within 7 days and an active approver; exception resolution
requires `email.send`; failed inbound trigger retry requires `email.write` or
`email.connections.manage`; connection/secret/grant/binding/quarantine
administration requires `email.connections.manage` organization-scoped.
Organization role grants apply to all projects; project role grants add only
that project. No route uses role names directly; handlers check permissions.

Connection metadata and secret routes require human sessions with the manage
permission. Inbound trigger configuration never allows a workflow package to
choose another connection or widen its grant. Cross-organization ids return
404. Every route has a default-deny route-map entry; a missing policy fails the
route review test. Drafts are project-scoped; there is no organization-wide
draft permission or route in the first slice.

### 8.2 API outline

All writes require `Idempotency-Key`; versioned resources use `ETag` and
`If-Match`; list routes use bounded filters, `limit` 1–100 (default 50) and a
cursor. Errors use Problem Details with safe codes and no content or secrets.

| Route | Use and permission |
| --- | --- |
| `GET /api/email/overview` | Safe counts, provider availability and required-permission state (`email.read`). |
| `GET /api/email/connections`, `GET /api/email/connections/{connectionId}` | List/read safe connection status and capabilities (`email.read`). |
| `POST /api/email/connections` | Create a pending connection (`email.connections.manage`). |
| `PATCH /api/email/connections/{connectionId}` | Change safe name/config/status (`email.connections.manage`, `If-Match`). |
| `DELETE /api/email/connections/{connectionId}` | Disconnect, revoke remote where supported, remove secret (`email.connections.manage`, `If-Match`). |
| `PUT /api/email/connections/{connectionId}/secret` | Write-only set/rotate local credential bundle or OAuth secret; returns status only (`email.connections.manage`, `If-Match`). |
| `DELETE /api/email/connections/{connectionId}/secret` | Remove stored secret (`email.connections.manage`, `If-Match`). |
| `POST /api/email/connections/{connectionId}/verify` | Verify TLS/auth/scopes without sending mail (`email.connections.manage`). |
| `POST /api/email/connections/{provider}/start`, `GET /api/email/connections/{provider}/callback` | OAuth PKCE start/callback for `google` or `microsoft` when configured (`email.connections.manage`; callback requires matching session/state). |
| `PUT /api/email/connections/{connectionId}/projects/{projectId}` | Set project grant operations (`email.connections.manage`). |
| `DELETE /api/email/connections/{connectionId}/projects/{projectId}` | Revoke project grant (`email.connections.manage`). |
| `GET/POST /api/email/drafts` | List project drafts (`email.read`, project visibility) or create a project draft with required `projectId` (`email.write`, active `draft` grant). |
| `GET /api/email/drafts/{draftId}` | Read draft, versions, approval and current send metadata (`email.read`, project visibility). |
| `PATCH /api/email/drafts/{draftId}` | Create a new immutable plain-text version (`email.write`, `If-Match`, project draft grant; `body_html` is rejected). |
| `POST /api/email/drafts/{draftId}/submit` | Move to pending approval (`email.write`, `If-Match`). |
| `POST /api/email/drafts/{draftId}/approve` | Human approval and queue one send (`email.send`, project send grant, human-only, approver != recorded human creator, `If-Match`). |
| `POST /api/email/drafts/{draftId}/reject` | Human rejection (`email.send`, human-only, `If-Match`). |
| `POST /api/email/drafts/{draftId}/cancel` | Cancel an unapproved draft by its owner with `email.write`, or a queued send before handoff with `email.send`; `If-Match`. |
| `GET /api/email/sends`, `GET /api/email/sends/{sendId}` | Send queue/history and open exception detail (`email.read`). |
| `POST /api/email/sends/{sendId}/retry` | Retry only a `failed` send (`email.send`, human-only). |
| `POST /api/email/send-exceptions/{exceptionId}/resolve` | Resolve open unknown-outcome exception with bounded note (`email.send`, human-only). |
| `GET/POST /api/email/inbound-bindings` | List bindings (`email.read`) or create one active binding per mailbox (`email.connections.manage`, human-only; requires `sender_auth_policy`). |
| `GET/PATCH/DELETE /api/email/inbound-bindings/{bindingId}` | Read (`email.read`) or change/disable (`email.connections.manage`, human-only, `If-Match`). |
| `GET /api/email/inbound-receipts`, `GET /api/email/inbound-triggers` | Bounded receipt/trigger history (`email.read`, project visibility). |
| `GET /api/email/inbound-quarantine` | List quarantined receipts with safe metadata/evidence (`email.read`, project visibility). |
| `POST /api/email/inbound-receipts/{receiptId}/release` | Human review release: re-fetch bounded message, revalidate allowlist/mapping, record an explicit override reason when auth failed/unavailable, create one trigger (`email.connections.manage`, human-only, `Idempotency-Key`, `If-Match`). |
| `POST /api/email/inbound-receipts/{receiptId}/reject` | Reject a quarantined receipt without trigger (`email.connections.manage`, human-only, `Idempotency-Key`, `If-Match`). |
| `POST /api/email/inbound-triggers/{triggerId}/retry` | Retry a failed inbound trigger (`email.write` or `email.connections.manage`; uses stored mapped snapshot). |

### 8.3 UI outline

- **Connections** tab: provider cards, status (`pending`, `active`,
  `needs_reauth`, `disabled`, `revoked`), verification time, account label,
  project grants, verify/reconnect/disconnect, OAuth consent explanation and
  local secret form. Stored secrets never display. Secret status, vault
  unavailable, missing configuration, scope-not-approved, needs-reauth and
  loading/empty/error states are explicit.
- **Drafts** tab: project-scoped draft list, structured plain-text composer
  (required project, from connection identity, recipients, subject, plain text
  only, artifact attachments and optional project/Operations/run links),
  immutable version history and approval panel. There is no HTML field in the
  first slice. The approval dialog shows exact recipients, attachment
  names/sizes, content hash prefix and the no-recall warning; approval is
  disabled for the recorded human creator with a message that another human
  must approve. Rejected, cancelled, expired and conflict states stay visible
  in place.
- **Sends** tab: filters by connection/status, bounded paging, attempt count,
  safe error code/text, provider message reference when present, retry only on
  `failed`, and open unknown-outcome exception resolution with a note. It
  never offers retry for `unknown` and never shows message body/recipient
  addresses beyond what the approval/draft view needs.
- **Inbound** tab: binding editor (connection, project, workflow version,
  service identity, sender allowlist, required sender-authentication policy,
  mapping rows, limits), receipt and trigger history, quarantine review with
  safe evidence metadata and release/reject controls, status badges, run links,
  retry for failed triggers and cursor health. Quarantine review opens the
  provider mailbox for content inspection; it never shows raw MIME in
  StoryForge. No public URL field is shown because no public route exists.
- Accessible tabs with keyboard arrow/Home/End behavior, labelled forms,
  visible focus, live regions, permission-denied state without controls,
  responsive layouts and a `/email` axe/responsive scan in browser E2E.

## 9. Threat model and controls

| Threat | Control |
| --- | --- |
| Mail password or OAuth token stolen from database or backup | Secrets live only in the managed vault; `email.db` stores only the opaque reference; full backup is encrypted; partial backup excludes email data and secrets; logs/audit/API never include values. |
| Provider token leaked through logs, UI or diagnostics | No token in responses, errors, logs, audit, diagnostics, screenshots or browser storage; resolve route is admin runtime-only; diagnostics redaction tests include sentinel tokens, codes and mail bodies. |
| Consent phishing, CSRF, state replay or scope escalation | Disabled-by-default provider config, exact operator endpoints, new email OAuth state with provider/redirect binding, single-use atomic consume, PKCE, exact scope equality check, CSRF/session on start/callback, explicit consent text. State is single-process only and documents that limit. |
| Sender spoofing or wrong From header | Sender derives from verified connection identity; no custom From or raw headers; provider sending uses authenticated identity; local SMTP enforces configured envelope/header address. |
| StoryForge mail triggers its own workflow | Host-only sent marker plus stored provider/RFC message IDs and thread id; inbound worker suppresses matches before mapping; loop tests cover Sent-folder, Gmail/Graph list and self-addressed mail. Marker stripping by forwarding/aliases is a documented limit; identity checks are best effort. |
| Duplicate email from retries, crash or two workers | Unique idempotency key and lease; adapter has no internal retry; persisted handoff phase; only pre-handoff rows retry; lease-expired post-handoff becomes `unknown` and opens an exception; `unknown` never replays; manual retry only `failed`; provider message id recorded when returned. |
| Timeout after provider accepted a message | Mark `unknown` and open an exception; human resolves with note only; resend requires a new draft version and new approval. |
| Post-handoff audit failure causes duplicate delivery | Mandatory audit preflight before approval/queue and handoff; after provider acceptance, audit failure records `email.send.audit_gap` and a non-retryable exception while keeping the accepted send state. No webhook-style reset to pending or retry. |
| Forged inbound mail triggers a workflow | No public endpoint; authenticated provider poll; allowlist is routing only; provider/relay authentication evidence required (SPF/DKIM/DMARC aligned with From or provider attestation); missing/failed evidence is quarantined for human review in the provider mailbox; release re-fetches and revalidates; one active binding per mailbox; max message size; closed data-only mapping; typed workflow validation; host run boundary with service identity checks. |
| Mailbox spam or flood causes run quota exhaustion | Provider poll caps, trigger rate limit, binding limits, sender allowlist, bounded retries, failed/visible receipts; no automatic reply or forwarding. |
| SSRF through user-supplied SMTP/IMAP host | Operator allowlist of exact host:port, TLS mandatory, no redirects, pinned connection, blocked loopback/link-local/metadata addresses unless explicitly allowed, certificate validation, bounded timeout. |
| HTML injection or active content in drafts/inbound | Drafts are plain text only; `body_html` is rejected until an approved sanitizer exists. Inbound HTML is reduced to bounded text with scripts, forms, remote images and active content removed; UI renders text safely; no tracking pixels. Mapped inbound content is untrusted data and never executable instructions. |
| Path traversal or unauthorized attachment access | Attachments are project artifact ids/versions only, checked by project access and artifact store; no caller filesystem path; bounded media allowlist and size; content read through existing artifact path. |
| Cross-organization or cross-project data access | Active organization from principal; ids are org-scoped and cross-org returns 404; project grants and visibility checks on every draft, send, inbound binding and history route; no client-supplied organization authority. |
| Secret or content exposure in audit | Safe metadata allowlist rejects unknown keys and free text; email addresses, subjects, bodies, attachment names, tokens and codes are forbidden; tests assert sentinels absent. |
| Restore loses vault, old archive or leaves stale connections | Restore tests include `email.db`; restored connections stay `disabled`/unverified until explicit verify; missing vault entry fails closed with safe state; no environment fallback; revoked connections stay revoked; old archive migrates through explicit schema steps or starts empty; organization purge and reset-owner remove vault entries before rows in dependency order. |
| Provider terms, quota or account suspension | Provider adapters surface safe quota/reauth errors, no automatic retry storm, operator-configurable enabled providers, external acceptance record and explicit provider account responsibility. |

## 10. Limits, retention, non-goals and reopen conditions

### 10.1 Proposed limits

- Connections: name 1–120 printable characters; at most 20 active connections
  per organization (implementation may lower, not raise without review).
- Drafts: project-scoped; recipients maximum 50 total; subject 1–200
  characters; text body 1–64 KiB UTF-8; HTML rejected in the first slice;
  attachments maximum 5, total 15 MiB; each artifact content read capped by
  the artifact service; content hash SHA-256; creator cannot approve own
  draft.
- Sends: lease 2 minutes; timeout 30 seconds; maximum 5 attempts; backoff
  30 seconds doubling to 15 minutes; approval/send queue expiry 24 hours;
  handoff phase persisted before provider send; only pre-handoff rows retry;
  list page 1–100 entries, default 50.
- Inbound: one active binding per connection/mailbox; message 256 KiB–1 MiB
  (default 256 KiB); poll batch 1–50; interval 60–3600 seconds; sender allowlist
  1–50 entries; mapping maximum 16,384 UTF-8 bytes with the shared mapping
  bounds; bounded `mapped_inputs_json`; sender authentication evidence required
  or quarantine; no attachment bytes fetched.
- Triggers: maximum 5 attempts with the same backoff; trigger lease 2 minutes;
  timeout per attempt 30 seconds; maximum 60 triggers per minute per binding.

### 10.2 Retention

- Active drafts expire after 30 days if not sent.
- Draft bodies, recipients, attachment references and content versions are
  purged 7 days after a terminal state (`sent`, `rejected`, `cancelled`,
  `unknown` exception resolved or closed). For `failed`, that 7-day period is
  the manual retry window: the content stays until 7 days after the send
  entered `failed`, then is purged; retry is refused after purge with
  `email.send.retry_expired`. Send metadata, provider message/thread refs,
  receipts, trigger history, cursors and resolved exceptions are kept for 30
  days by default in `email.db`, matching Calendar/Reporting/Webhooks retention
  conventions. Open exceptions are
  never purged; after resolution they follow the 30-day window from
  resolution. A per-host environment override may lower or raise the metadata
  window within an approved bound (for example 1–365 days) and is documented
  with operator cleanup commands.
- Audit records follow the existing audit retention and are not part of
  `email.db` cleanup.
- Mapped trigger inputs (`mapped_inputs_json`) follow trigger retention and
  are purged with the trigger; run snapshots follow run retention. Quarantine
  metadata follows the 30-day receipt window; open quarantine blocks cleanup
  only until reviewed or expired by policy. Sent markers and provider/RFC
  message IDs follow send metadata retention and are purged with send metadata.
- The 7-day failed-retry window is intentional: it covers a bounded operator
  fix cycle while limiting how long draft bodies and recipients remain in
  `email.db`. The 24-hour approval expiry and retention cleanup run in the
  existing host startup/periodic loop with bounded batches. A host operator
  override may change the metadata window within the approved bound and is
  documented; changing the failed-retry window or approval expiry requires a
  new decision.
- Organization purge and `--reset-owner` remove vault entries before all
  `email.db` rows; if vault removal fails, row deletion does not proceed.
  Full-instance restore validates every table and schema version before
  accepting the archive, leaves connections disabled/unverified, and never
  auto-enables work. Older archives migrate through explicit schema steps or
  restore an empty current email database. Partial backup excludes email data.
  Audit-gap diagnostics follow audit retention, not `email.db` cleanup.

### 10.3 Non-goals

- No stored mailbox mirror, no Gmail/Graph draft creation, no sent-copy sync,
  no read/unread or folder mutation, no bulk marketing, no mailing-list
  management, no bounce/complaint webhook processing, no SMTP server, no IMAP
  server and no transparent proxy.
- No HTML drafts or HTML sanitizer in the first slice; `body_html` is rejected
  until a sanitizer dependency is separately approved. Organization-wide drafts
  and multiple active bindings per mailbox are also out of scope.
- No Gmail Pub/Sub or Graph change-notification push endpoint in the first
  release.
- No attachment content scanning or antivirus guarantee; the host bounds
  types and sizes and the operator remains responsible for attachment trust.
- No automatic external delivery for calendar invitations, report schedules or
  Operations notifications beyond this explicit email contract; those modules
  can call the draft boundary later under separate approved issues.
- No paid service, hosted relay or provider account is added to the
  repository. Gmail/Graph live OAuth, verification, CASA and tenant admin
  consent are external acceptance, not deterministic test claims.

### 10.4 Reopen conditions

Reopen or split a new issue if any of these becomes required:

- a public inbound email endpoint, Gmail Pub/Sub, Graph change notifications
  or provider webhooks;
- organization-wide drafts, a single-user self-approval exception, or multiple
  active ingestion bindings per mailbox;
- HTML drafts and an approved sanitizer dependency;
- shared-state/multi-instance OAuth state, idempotency or worker leadership;
- user-owned personal mailbox connections or delegated/shared mailbox sending
  (`Mail.Send.Shared`, Gmail delegates, aliases beyond the verified account);
- SMTP/IMAP OAuth (XOAUTH2) for Gmail/Microsoft 365 (the API adapters are the
  approved path);
- attachment scanning, content retention longer than the bounded draft
  window, mailbox-wide search or full message archive;
- a declarative workflow step type for email draft creation beyond the
  host-mediated boundary;
- provider billing/terms changes, restricted-scope review requirements or
  quotas that alter the first-slice scope.

## 11. Acceptance mapping

| Issue #1133 acceptance criterion | Design evidence |
| --- | --- |
| Design record compares provider options, costs/licensing, security/privacy boundaries and system-of-record behavior. | §3.3 provider comparison; §3.4 first provider; §3.5 system-of-record decision; §9 threat controls; §10 external/paid separation. |
| Connection, consent, vault, draft/send approval, inbound processing, audit and retention contracts are proposed. | §4 storage/vault/backup; §5 connection/consent/verification; §6 drafts/approval/outbox/audit; §7 inbound polling/mapping/dedupe/triggers; §8 permissions/API/UI; §10 retention. |
| Follow-up issues are split by provider and capability; paid/externally verified items are clearly separated. | §12 child issue mapping, including #1154–#1159 dependencies, external verification and paid/licensing notes. |
| No code implementation in the spike. | This change adds only design documentation; no `StoryForge.Email` project, schema, route, UI or provider code is added. |

## 12. Mapping to child implementation issues

The child issue order keeps deterministic shared state ahead of live provider
code. These scope amendments are approved with the design record. Child issues
#1154–#1159 remain blocked until the amended record is reviewed, dependency
relationships are updated, and implementation is explicitly approved.

| Child issue | Scope in this design | Dependencies and acceptance test criteria |
| --- | --- | --- |
| #1154 — Email connection model, consent and managed-vault configuration (1–2 PM) | Add `StoryForge.Email`/`email.db` connection, project grant, secret reference, connection status, durable idempotency and retention schema; runtime vault routes and host `RuntimeEmailSecretVault`; provider options/config gates for local/Gmail/Graph; new email OAuth state bound to provider/redirect/user/org with atomic consume and single-process note; exact RBAC permission matrix/route map; `email` audit category; backup/restore/purge/old-archive/reset-owner hooks; Connections UI and denied/error/vault-unavailable states. No provider network send or inbound worker yet. | No prerequisites beyond this approved record. Deterministic tests: schema/version/constraints, cross-org ids, vault set/status/remove/resolve without secret leaks, fake OAuth provider/redirect state and replay/scope rejection/vault rollback, connection status transitions, project grants, exact role/permission matrix, audit allowlist, full backup restore with connections disabled/unverified, old-archive migration and purge ordering. Scope amendment: #1154 includes only the shared connection/consent/vault foundation; Gmail/Graph HTTP clients belong to #1157/#1158. |
| #1155 — Email draft, mandatory human approval and audited send queue (1.5–2.5 PM) | Add project-scoped immutable plain-text draft versions (`project_id NOT NULL`, no `body_html`), structured validation including filename/display-name control-character rejection and MIME encoding, artifact references, optional Operations/run context links, host-mediated human draft boundary, approval by a different active human (creator self-approval forbidden), expiry consuming the version and requiring a new version, content-hash binding, send outbox with persisted handoff phase, durable idempotency, retries, unknown/audit-gap exceptions, send history API/UI and audit events. Use deterministic fake provider, fake clock/worker and crash-point tests. | Needs #1154. Deterministic tests: project requirement, draft versioning/content hash, edit invalidates approval, creator cannot approve own draft, service/agent cannot approve, approver active/permission recheck at dispatch, expired approval requires new version, handoff crash points (before, after start, after acceptance, audit failure), only pre-handoff retry, post-handoff lease expiry becomes unknown, post-handoff audit failure keeps accepted send, stale ETag/idempotency replay, unknown never replays, exception note, cleanup loop/retention, UI/denied/accessibility. Scope amendment: #1155 includes the host-mediated draft creation boundary and provenance fields but not a declarative workflow step type; that step is a later approved issue. |
| #1156 — Local SMTP/IMAP email adapter and connection verification (1.5–2.5 PM, revised after library selection) | Select and licence/SBOM-review a mail/MIME library or bounded implementation before starting. Add `IEmailProvider` local adapter and deterministic fake SMTP/IMAP servers; TLS/STARTTLS, authentication, IMAP login/select and canonical `folder:UIDVALIDITY:UID` identity, send envelope/MIME construction with host sent marker and MIME header/filename encoding, connection verification without test send, host allowlist/SSRF controls, safe fetch bounds (RFC822.SIZE/BODYSTRUCTURE, allowed text parts, no attachment bytes), trusted-relay authentication-evidence extraction with quarantine input, provider error mapping/handoff phase classification, local credential bundle handling and capability flags. Implements bounded inbound poll fetch capability for #1159 but not mapping/receipts/triggers. | Needs #1154, #1155 and the mail/MIME library decision. Deterministic tests: allowed host:port and TLS required, certificate failure, allowlist refusal, auth failure/reauth, MIME encoding/recipient caps, pre-handoff retryable failures vs post-DATA unknown, oversized/malformed MIME/attachment refusal before body download, fake IMAP UIDVALIDITY/cursor fetch bounds, sent marker/RFC id capture, no secret in logs/audit/API. External acceptance: real SMTP deliverability, DNS SPF/DKIM/DMARC, trusted-relay configuration and live mailbox credentials are operator evidence, not claimed by tests. |
| #1157 — Optional Gmail API email provider (1.5–2.5 PM) | Add Gmail API adapter for outbound send using `gmail.send` and optional inbound bounded read using `gmail.readonly` behind a separate disabled scope gate; operator Google Cloud/OAuth configuration; email OAuth state/PKCE/consent reuse; refresh/revoke/reauth; exact scope validation; sent-marker/provider/RFC id capture and loop suppression data; provider authentication evidence extraction for quarantine policy; safe metadata/body-part fetch bounds; deterministic fake Gmail provider and fault tests. No Gmail draft creation or mailbox mutation before approval; no Pub/Sub push. | Needs #1154, #1155; inbound receipt/trigger integration also needs #1159 and is gated behind the restricted-scope review path. Deterministic tests with fake provider cover provider/redirect state and token exchange/refresh/revoke, scope mismatch, vault failure, send result mapping, quota/429, unknown outcome, sent-id/loop-suppression data, fetch bounds and no secret/content leak. External/paid acceptance: Google Cloud project, OAuth consent/verification, restricted-scope CASA/security assessment if inbound is enabled, real Workspace account and provider quotas/terms. Issue description must keep draft/send/read scope exact: no Gmail draft creation, no application permission substitute and no inbound path without scope gate. |
| #1158 — Optional Microsoft Graph/Outlook email provider (1.5–2.5 PM) | Add Graph adapter for delegated `Mail.Send` and bounded `Mail.Read` polling; operator Entra app registration, email OAuth state/PKCE, tenant-policy-dependent admin consent prerequisites, refresh/revoke/needs-reauth, exact scope validation, sent-marker/provider/RFC id capture and loop suppression data, provider authentication evidence extraction for quarantine policy, safe metadata/body-part fetch bounds, deterministic fake Graph provider and fault tests. No application permissions, no `Mail.Send.Shared`/`Mail.ReadWrite` in first slice, no basic SMTP/IMAP auth, no change notifications, no provider drafts. | Needs #1154, #1155; inbound receipt/trigger integration also needs #1159. Deterministic tests with fake provider cover token/scope/consent state, tenant id validation, send/read result mapping, quota/auth/unknown outcome, sent-id/loop-suppression data, fetch bounds and no secret leak. External/paid acceptance: Microsoft 365/Exchange Online licensed mailbox, Entra tenant admin consent (tenant-policy-dependent) and provider terms; personal Outlook.com accounts deferred. Issue description must name delegated `Mail.Send`/`Mail.Read` only and no application permissions or drafts. |
| #1159 — Inbound email ingestion, dedupe and workflow trigger mapping (1–2 PM) | Add one active inbound binding per mailbox, sender allowlist as routing, required sender-authentication policy with provider/relay evidence, quarantine receipts and human release/reject, per-binding cursor checkpoints, canonical IMAP identity (folder/UIDVALIDITY/UID), bounded polling worker, sent-marker/ID suppression before mapping, dedupe/conflict receipts, normalized envelope, closed data-only mapping, trigger jobs with bounded `mapped_inputs_json`, retry/manual retry and run links, inbound history/quarantine API/UI and audit events. First live path uses #1156 local IMAP; #1157/#1158 add provider polls after their adapters exist. No public endpoint and no push. | Needs #1154, #1155 and a provider adapter; first live slice needs #1156. Deterministic tests: allowlist rejection, sender-auth fail/missing quarantine and release revalidation, spoofed sender, one-binding uniqueness, sent-marker/self-mail/forward loop suppression, safe fetch bounds/size/mapping validation, duplicate same hash, conflict different hash, cursor advance atomicity with mapped snapshot, audit unavailable, vault/connection failure, trigger retry/backoff using stored snapshot, host actor/permission recheck, untrusted content is not instructions/policy override, no raw MIME/attachment/secret persistence, history UI states and accessibility. External acceptance: live mailbox polling with real local server/Gmail/Graph credentials, trusted relay evidence, provider rate limits and consent as applicable. |

### 12.1 Paid and external items separated from code

| Item | Kind | Owner and evidence |
| --- | --- | --- |
| Mail/MIME library selection, licence and SBOM review | Repository dependency prerequisite for #1156 | Select a reviewed library or bounded implementation, record licence/SBOM approval, fake-server strategy and revised estimate before #1156 starts. No unreviewed mail dependency is added to the host. |
| Local mail server/mailbox credentials, trusted relay evidence and internet deliverability (SPF/DKIM/DMARC) | External account/operator | Customer/operator; record sanitized verification of connection auth, trusted-relay authentication evidence and a real test send outside deterministic tests. |
| Google Cloud project, OAuth consent, `gmail.send` sensitive-scope review and restricted-scope verification/CASA for inbound | External/paid review and potential assessment cost | Owner named in host configuration (`OAuthVerificationOwner`/`LegalOwner`/`PublicHostingOwner`); record approval, configured scopes and live consent/callback evidence. Do not claim approval before it exists. |
| Google Workspace/consumer account quotas, trial vs paid limits and Scaled Tier billing | Customer provider account cost | Customer/operator; document quota and provider terms at live acceptance; limits can change. |
| Microsoft Entra app registration, tenant admin consent and Microsoft 365/Exchange Online licence | Customer account/admin approval/cost | Customer admin; record tenant id, delegated scopes and admin consent evidence. |
| Provider terms, limited-use/privacy requirements and account suspension policy | External legal/provider terms | Owner/legal review; no bulk marketing or resale. |

## 13. References

Repository references:

- `docs/design/provider-credentials.md` — managed vault, admin runtime routes,
  No environment fallback.
- `docs/design/platform-calendar.md` — OAuth connection lifecycle, PKCE/state,
  scope checks, vault and backups.
- `docs/design/platform-webhooks.md` — closed mapping grammar, inbound receipt
  ordering, trigger worker and host run boundary.
- `docs/design/business-operations-layer.md` — Operations outbox, idempotency,
  audit and integration boundaries.
- `docs/design/security-audit.md` — mandatory audit, safe metadata, redaction.
- `src/inference/storage/connections.py`, `src/inference/api/routes.py` —
  managed vault secret services and admin routes.
- `dotnet/src/StoryForge.App/Web/Calendar/`, `Web/Operations/`,
  `Web/Webhooks/`, `Web/Workflows/IHostRunStarter.cs` — reusable host
  boundaries.
- `dotnet/src/StoryForge.App/Security/RbacCatalog.cs`,
  `dotnet/src/StoryForge.App/Audit/AuditContract.cs`,
  `dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService.cs`.

Provider references (current at design time; verify before live acceptance):

- Gmail API scopes and restricted/sensitive classifications:
  <https://developers.google.com/workspace/gmail/api/auth/scopes>
- Gmail API quotas and sending limits:
  <https://developers.google.com/workspace/gmail/api/guides/quotas>
- Google Workspace API usage tiers and quotas:
  <https://developers.google.com/workspace/guides/quota-usage-tiers>
- Google restricted-scope verification:
  <https://developers.google.com/identity/protocols/oauth2/production-readiness/restricted-scope-verification>
- Google Workspace user-data policy and CASA:
  <https://developers.google.com/workspace/workspace-api-user-data-developer-policy>
- Google Workspace Gmail sending limits:
  <https://knowledge.workspace.google.com/admin/gmail/gmail-sending-limits-in-google-workspace>
- Microsoft Graph permissions reference (`Mail.Send`, `Mail.Read`,
  `Mail.ReadWrite`):
  <https://learn.microsoft.com/en-us/graph/permissions-reference>
- Microsoft Graph sending as another user:
  <https://learn.microsoft.com/en-us/graph/outlook-send-mail-from-other-user>
- Microsoft 365 / Exchange Online service description:
  <https://learn.microsoft.com/en-us/office365/servicedescriptions/exchange-online-service-description/exchange-online-service-description>
- Exchange Online basic authentication deprecation and SMTP AUTH:
  <https://learn.microsoft.com/en-us/exchange/clients-and-mobile-in-exchange-online/deprecation-of-basic-authentication-exchange-online>
  and
  <https://learn.microsoft.com/en-us/exchange/clients-and-mobile-in-exchange-online/authenticated-client-smtp-submission>
- Microsoft identity platform user and admin consent:
  <https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/user-admin-consent-overview>
