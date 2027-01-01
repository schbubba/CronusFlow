# Email drafts, human approval, send queue and local SMTP/IMAP adapter

Status: implemented for issues #1155 and #1156 on top of the #1154 email
connection foundation. External live SMTP/IMAP deliverability, DNS
(`SPF`, `DKIM`, `DMARC`), trusted-relay configuration and real mailbox
credentials remain operator evidence and are not claimed by repository tests.
Record a live run in the
[live email acceptance evidence template](reports/external-acceptance-live-email-2026-12-28.md).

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
  `host:port` entries in `CronusFlow:Email:LocalHosts` (`465`/`993` implicit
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
- Inbound sender authentication fails closed unless the topmost `Received`
  header and the first `Authentication-Results` authserv-id both match
  operator-configured `CronusFlow:Email:TrustedRelayAuthServIds`, and the
  authenticated `header.from` domain aligns with the message From address.
  Duplicate or lower forged evidence never overrides the transport-added
  headers; parsing preserves header order and first-header values. Evidence is
  reduced to safe `authserv=...;spf=...;dkim=...;dmarc=...` metadata for
  quarantine policy input. Message bodies and credentials are never logged or
  returned in API errors.
- Local credential bundle: JSON object with `username` and either shared
  `password` or `smtpPassword`/`imapPassword`. It is stored only in the managed
  vault at `vault://email/{organizationId}/{connectionId}` and resolved by the
  host only at verification/send/fetch dispatch.

## Optional Gmail API provider (#1157)

### Google Cloud setup and scopes

The Gmail adapter is disabled by default and is enabled only through host
configuration (`CronusFlow:Email:Google`): `Enabled`, `ClientId`, `RedirectUri`
and the inbound-review gates. The client secret comes only from
`CRONUSFLOW_EMAIL_GOOGLE_CLIENT_SECRET`; configuration files that contain a
client secret are rejected. An operator creates a Google Cloud project, OAuth
consent screen and desktop/web OAuth client with the approved redirect URI.

Approved OAuth scopes are exact-set validated:

- outbound send only: `https://www.googleapis.com/auth/gmail.send`;
- inbound read (only when `InboundReadEnabled=true` and
  `RestrictedScopeReviewAccepted=true`): add
  `https://www.googleapis.com/auth/gmail.readonly`.

No Gmail draft-creation API is implemented. Every send still requires the host
draft, a different active human approver, and the audited send outbox. Gmail
sends use `users.messages.send` only; provider/thread IDs are recorded when
returned and `X-StoryForge-Sent-Marker` plus RFC Message-ID support loop
suppression. The OAuth token bundle (access/refresh token, expiry and granted
scopes) is stored only in the managed vault; tokens and authorization codes are
never returned to the browser, logged, or included in errors or audit.

Token refresh persists a rotated refresh token when the provider returns one;
send-only verification validates the active token and exact approved scope set
through Google's OAuth token-info endpoint without calling the read-scoped
profile endpoint. Because `gmail.send` cannot read the mailbox profile, Gmail
OAuth start requires `accountEmail` (the connected mailbox address); the
callback stores it as the connection account label and sends use it as the
MIME From address. Verification fails with `provider.identity_unavailable`
when no valid mailbox address is stored; `invalid_grant` and HTTP 401 move the connection to
`needs_reauth` with safe `connection.auth_failed` handling. Quota/429 and transient 5xx failures map to
bounded pre-handoff retries; definite 400/403 failures do not retry. Revoking a
connection attempts Google's revoke endpoint with the stored token before local
secret removal. Gmail read polling preflights `sizeEstimate` and part metadata
before requesting a message body and never downloads attachment bytes. HTML-only
messages are reduced to bounded plain text; attachment or oversize messages are
rejected with safe codes.

Google OAuth verification and restricted-scope/CASA review are
scope- and deployment-dependent, and Workspace/verification costs may be
customer-paid. Live Gmail consent, verification, quota and deliverability
acceptance is external evidence and is not claimed by repository tests.

## Optional Microsoft Graph/Outlook provider (#1158)

### App registration, delegated scopes and tenant consent

Enable through `CronusFlow:Email:Microsoft` (`Enabled`, `ClientId`, `TenantId`,
`RedirectUri`, `InboundReadEnabled`). The client secret comes only from
`CRONUSFLOW_EMAIL_MICROSOFT_CLIENT_SECRET`. Register an Entra application with
the approved redirect URI and delegated permissions only:

- always: `Mail.Send` (plus standard OIDC scopes `openid`, `profile`, `email`
  and `offline_access` for consent identity and refresh tokens);
- inbound read only when enabled: delegated `Mail.Read`.

Application permissions, `Mail.Send.Shared`, `Mail.ReadWrite`,
`Mail.ReadWrite.Shared`, `Mail.Read.Shared` and `.default` are rejected.
Granted scopes must equal the approved set exactly. Microsoft 365 work/school
licensing and tenant-admin consent are external prerequisites that depend on
tenant policy; personal Outlook.com is deferred. No Microsoft 365 requirement
is added to local-first CronusFlow use.

Sends use delegated `POST /me/sendMail` only; no provider draft is created.
Sent markers and RFC Message-ID headers are attached to the Graph message for
loop suppression. Verify uses the delegated token/identity and exact scope
check; refresh persists rotated tokens; throttling uses bounded `Retry-After`
backoff; consent/permission refusals map to safe codes without tokens. Inbound
fetch uses delegated `Mail.Read` with message delta polling, checks
`hasAttachments` and message size before fetching body content, never calls the
attachment content endpoint, strips active HTML content, and extracts bounded
authentication evidence. Live tenant consent, licensing and Microsoft 365
mailbox acceptance remain external evidence.

## Inbound email ingestion and workflow triggers (#1159)

- Inbound processing is poll-only. No public inbound email HTTP route, Gmail
  Pub/Sub push or Microsoft Graph change notification is added. Polling is
  disabled for a binding until an operator creates one on an active verified
  connection with an active project `inbound` grant, active project, published
  workflow version and active service identity with project
  `workflow.execute`. One active binding per mailbox connection is enforced.
- An allowlist is routing only, never sender authentication. `senderAuthPolicy`
  requires authenticated provider/relay evidence: `provider_authenticated`
  cannot be satisfied by the local IMAP adapter and quarantines its messages,
  while `trusted_relay` and `spf_dkim_dmarc` require passing SPF/DKIM or DMARC
  evidence. Missing, failed or ambiguous sender authentication produces a
  `quarantined` receipt and never starts an
automated workflow. A human with `email.connections.manage` reviews the message
  in the provider mailbox and releases or rejects it. Release re-fetches the
  bounded message by provider identity, re-runs allowlist/mapping/target checks,
  requires a bounded override reason when authentication failed or was
  unavailable, creates one trigger, and is audited. Reject creates no trigger.
- Message identity uses canonical provider IDs (`imap:{folder}:{uidvalidity}:{uid}`,
  `gmail:{messageId}`, `graph:{messageId}`) plus RFC Message-ID and a payload
  hash. Replays become duplicate receipts; the same identity with different
  content is rejected with `event.conflict`; no second trigger is created.
  CronusFlow-originated mail is suppressed by the sent marker, stored provider
  message/thread IDs and stored RFC Message-ID before mapping (`loop.self_sent`).
  Forwarding or aliases can strip markers; identity suppression is best effort
  and documented as a limit.
- Mapping uses the same closed JSON Pointer/constant grammar as webhook inbound
  mapping and validates mapped values against the published workflow input
  models. Raw mail, MIME, headers and attachment bytes are never persisted;
  only safe receipt metadata, hashes, cursor checkpoints and the bounded
  `mapped_inputs_json` snapshot needed to start or retry a trigger are stored.
  Trigger retries read the stored snapshot and never re-fetch or re-parse mail.
  Inbound content is untrusted workflow data and cannot become host
  instructions or override workflow/package policy.
- Limits: message size 256 KiB–1 MiB (default 256 KiB), 1–50 messages per poll,
  poll interval 60–3600 seconds, allowlist 1–50 entries, mapping and mapped
  inputs at most 16,384 UTF-8 bytes, five trigger attempts with 30-second to
  15-minute backoff, 120-second trigger lease and 60 triggers per minute per
  binding. Attachment bytes are never downloaded; oversize or attachment
  messages are rejected before body download where the provider supports it.
- API routes are `GET/POST /api/email/inbound-bindings`,
  `GET/PATCH/DELETE /api/email/inbound-bindings/{bindingId}`,
  `GET /api/email/inbound-receipts`, `GET /api/email/inbound-quarantine`,
  `GET /api/email/inbound-triggers`,
  `POST /api/email/inbound-receipts/{receiptId}/release`,
  `POST /api/email/inbound-receipts/{receiptId}/reject` and
  `POST /api/email/inbound-triggers/{triggerId}/retry`. The `/email` page adds an
  Inbound tab showing a binding creation form, bindings/cursor health, receipt
  history, quarantine review with release/reject controls, and trigger history
  with retry.
- Audit records accepted, duplicate, rejected, quarantined, released and
  trigger outcomes with ids, statuses, counts and safe reason codes only; no
  addresses, subjects, bodies, headers, attachments, tokens or credentials are
  recorded. Cleanup purges expired inbound receipts and triggers with the
  configured metadata retention window. Schema migration 3 adds the inbound
  tables; migrations 1 and 2 remain readable.

## Deterministic tests

Focused tests cover immutable drafts, content hashes, creator self-approval
denial, project permission and grant checks, approval expiry requiring a new
version, pre-handoff retries, post-handoff lease expiry becoming unknown,
unknown-outcome replay refusal, approver recheck at dispatch, audit-gap
preservation, MIME header/filename encoding, allowlist refusal, TLS certificate
failure, SMTP auth failure, timeouts, IMAP size/attachment preflight with no
body download, cursor resumption, sent-marker loop suppression and secret
redaction. Gmail and Microsoft Graph tests use deterministic fake HTTP
responses for scope gates, delegated-only checks, token refresh/revocation,
quota/consent errors, bounded send/fetch, attachment non-download and loop
suppression. Inbound tests cover one-binding uniqueness, allowlist/quarantine,
dedupe/replay/conflict, loop suppression, mapping/target validation, release
revalidation/override, reject, trigger retry/rechecking, retention cleanup and
body/secret redaction. Live external server, Gmail and Microsoft acceptance is
intentionally not claimed.
