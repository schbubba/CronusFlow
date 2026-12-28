# Email drafts, human approval, send queue and local SMTP/IMAP adapter

Status: implemented for issues #1155 and #1156 on top of the #1154 email
connection foundation. External live SMTP/IMAP deliverability, DNS
(`SPF`, `DKIM`, `DMARC`), trusted-relay configuration and real mailbox
credentials remain operator evidence and are not claimed by repository tests.

## Safety model

- Email drafts are always project-scoped (`projectId` is required). There is no
  organization-wide draft route.
- Drafts are plain text only. Requests containing `bodyHtml` or `body_html` are
  rejected. Subjects, recipients, bodies, attachments and context links are
  bounded and validated.
- Every edit creates an immutable `email_draft_versions` row and a new content
  hash. Editing invalidates pending approval and queued state; a new approval is
  required.
- No send happens without an explicit human approval by a different active
  human with `email.send` on the project. The recorded human draft creator and
  the version editor cannot approve or reject their own draft. Service and agent
  identities cannot use the human approval boundary.
- Approval expires after 24 hours. An expired approval fails the queued send
  with `approval.expired` and consumes the draft version; a new immutable draft
  version and fresh approval are required.
- Workflows and automation may only use the host-mediated draft boundary
  (`CreateDraftAsync` with a recorded human actor); they never receive mail
  credentials, provider clients or a direct send path.
- The approver's active status and project `email.send` permission are checked
  again at dispatch. A revoked or inactive approver fails the send before
  handoff with `approval.approver_unauthorized`.

## Send outbox and unknown outcomes

- Approval and send queue insertion are one SQLite transaction. The queue uses
  the deterministic key
  `email-send:{draftId}:{draftVersion}:{contentHash}` and unique
  `(organization, connection, idempotency_key)`.
- A worker lease is 2 minutes, an attempt timeout is 30 seconds, and a send has
  at most 5 attempts with 30-second exponential backoff capped at 15 minutes.
- Before SMTP `DATA` (or another provider handoff), the worker persists
  `handoff_phase = handoff_started`. Only rows that stay before handoff
  (`handoff_phase = none`) retry automatically.
- A timeout, dropped connection or lease expiry after handoff moves the send to
  `unknown` and opens one `email_send_exceptions` row. Unknown sends are never
  replayed automatically or by the manual retry route. A human with
  `email.send` resolves the exception with a bounded note; a new draft version
  and approval are needed to send again.
- `provider_accepted` records provider/thread/RFC message IDs and a host-only
  `X-StoryForge-Sent-Marker` header for inbound loop suppression.
- If background audit fails after provider acceptance, the send stays
  `succeeded` and a non-retryable `email.send.audit_gap` exception is opened.
  It is never reset to pending or retried because of audit failure.
- Manual retry is limited to a failed pre-handoff send inside the 7-day window
  while the approver is still active and authorized.

## Retention and cleanup

- Active drafts expire after 30 days.
- Draft bodies, recipients, attachment references and versions are purged 7
  days after a terminal state (`sent`, `rejected`, `cancelled`, `expired`,
  resolved/closed `unknown`) or 7 days after a pre-handoff `failed` state.
- Send metadata, provider/RFC IDs, receipts, cursors and resolved exceptions
  are retained for 30 days by default in `email.db`. Open exceptions are never
  purged.
- Cleanup and 24-hour approval expiry run in bounded batches at host startup
  and in the existing host periodic loops. The send worker runs in the same
  host process; no second scheduler or renderer exists.
- `--reset-owner` and organization removal purge vault entries before rows.
  Full-instance backups include `email.db`; restore validates schema and
  foreign keys, disables and unverifies restored connections, and never
  auto-enables queued work. Partial host backups exclude `email.db`.
- Older archives without `email.db` restore an empty, current-schema store.
  Schema migration 2 adds drafts, immutable versions, approvals, the outbox and
  exceptions; migration 1 data remains readable.

## Permissions and API

- `email.read`: read project drafts, send history and exceptions.
- `email.write`: create/edit/submit drafts and cancel own draft before approval.
- `email.send`: approve/reject (not own draft), cancel queued send before
  handoff, retry failed send inside 7 days, resolve exceptions.
- `email.connections.manage`: connection verification, credentials, grants and
  administration.
- All routes are human-only, active-organization-scoped, default-deny and use
  `Idempotency-Key`; mutable resources use `ETag`/`If-Match`.
- Key routes: `POST /api/email/connections/{connectionId}/verify`,
  `GET/POST /api/email/drafts`, `GET/PATCH /api/email/drafts/{draftId}`,
  `/submit`, `/approve`, `/reject`, `/cancel`, `GET /api/email/sends`,
  `/sends/{sendId}/retry`, `GET /api/email/send-exceptions` and
  `/send-exceptions/{exceptionId}/resolve`. No cleanup or global purge route is
  exposed.
- Audit uses the `email` category with ids, statuses, versions, counts and safe
  error codes only. Email addresses, subjects, bodies, attachment names/bytes,
  credentials, tokens and free text are never recorded. Secrets are resolved
  only at dispatch through the managed vault.

## Local SMTP/IMAP adapter (#1156)

### Mail/MIME implementation decision

The adapter is a bounded implementation using only the .NET base class library
(`System.Net.Security`, `System.Net.Sockets`, `System.Security.Cryptography`
and `System.Text`); no new mail or MIME package is added. There is therefore no
new third-party licence or SBOM entry for #1156. MIME construction is
plain-text first slice, with RFC 2047 encoded headers, RFC 2231 encoded
attachment filenames, base64 transfer encoding and `X-StoryForge-Sent-Marker`.
Header injection and control characters are rejected. Inbound parsing enforces
plain text only and rejects multipart/attachment/HTML content.

### Configuration and controls

- Local providers are disabled by default. The operator must list exact
  `host:port` entries in `StoryForge:Email:LocalHosts` (`465`/`993` implicit
  TLS or `587`/`143` STARTTLS). Wildcards, URLs, user-supplied ports and
  unencrypted fallback are rejected.
- TLS certificate validation is mandatory; certificate errors map to
  `connection.tls_failed`. The adapter validates SMTP EHLO/AUTH and IMAP
  login/SELECT during `POST /api/email/connections/{connectionId}/verify`
  without sending a test message.
- SMTP submission enforces authentication, size limits, recipient caps,
  timeouts and envelope/header constraints. Failures before `DATA` are
  typed as pre-handoff failures/retries; ambiguous results after `DATA` become
  `unknown`.
- IMAP polling uses canonical identity `imap:{folder}:{UIDVALIDITY}:{UID}` and
  cursor state. It preflights `RFC822.SIZE` and `BODYSTRUCTURE`; oversize
  messages and messages with attachments are rejected before body download,
  attachment bytes are never downloaded, and sent markers/RFC IDs suppress
  looped messages.
- `Authentication-Results` evidence is reduced to safe
  `spf=...;dkim=...;dmarc=...` metadata for quarantine policy input.
  Message bodies and credentials are never logged or returned in API errors.
- Local credential bundle: JSON object with `username` and either shared
  `password` or `smtpPassword`/`imapPassword`. It is stored only in the managed
  vault at `vault://email/{organizationId}/{connectionId}` and resolved by the
  host only at verification/send/fetch dispatch.

## Deterministic tests

Focused tests cover immutable drafts, content hashes, creator self-approval
denial, project permission and grant checks, approval expiry requiring a new
version, pre-handoff retries, post-handoff lease expiry becoming unknown,
unknown-outcome replay refusal, approver recheck at dispatch, audit-gap
preservation, MIME header/filename encoding, allowlist refusal, TLS certificate
failure, SMTP auth failure, timeouts, IMAP size/attachment preflight with no
body download, cursor resumption, sent-marker loop suppression and secret
redaction. Live external server acceptance is intentionally not claimed.
