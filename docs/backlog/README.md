# External-dependency backlog

Status: register updated 2027-01-02.

This folder records backlog items deferred out of the GitHub issue tracker
because their remaining acceptance needs external input: a paid or independent
service, live provider credentials, production signing certificates, physical
devices, a fresh clean environment, named people, or owner/legal review. Moving
an item here is not a completion claim. The repository must not claim live
provider acceptance, a penetration test, signed production releases, physical
device verification, clean-environment acceptance, or legal clearance until the
required evidence exists.

When the external input becomes available, record the evidence in the linked
report, update this register, and restore a GitHub issue if more work remains.
The automated rolling maintainability report (#641) and other issues that can be
done from repository code and tests stay in the issue tracker.

## 2026-12-28 next-work recommendation (updated 2026-12-31)

The highest-value remaining levers are external acceptance (live email,
webhook, calendar, provider, external PostgreSQL/SQL Server host and signing
evidence; penetration test; legal and handover confirmations) and
maintainability follow-through (coverage metadata, design status headers and
timing-test stability). On 2026-12-28 the owner approved the driver/parser dependency
set and a narrow licence exception for the proprietary
`Microsoft.Data.SqlClient.SNI.runtime` 7.1.2 package; both adapters are
implemented in this batch, with opt-in local integration tests documented in
`dotnet/README.md`. Those checks skip unless operator-supplied servers are
configured; on 2026-12-28 they passed locally against PostgreSQL 16.16 and SQL
Server 2022 containers with a trusted localhost certificate. Live external
database acceptance remains external evidence and is not claimed. The other items above
remain blocked on external input.

The ready repository-only batch was therefore the 33 active #641 nightly-review
maintainability findings on the new webhook, email, database and reporting
modules: split the oversized modules with no behavior change and clear the
nightly report to 0 active findings without adding baseline suppressions. The
#979 update-check UX follow-ups (Settings status card, diagnostics bundle entry,
opt-in background check) stay open as the next repository-only candidate.

## Register

| Source issue | Subject | External input needed | Evidence already in repository | Remaining acceptance |
| --- | --- | --- | --- | --- |
| #971 | Independent penetration test and remediation | Independent security tester and testing budget | Security controls, automated tests, [security overview](../security-overview.md), disclosure policy and security design | Written scope, independent report, triage and fixes, retest evidence |
| #975 | Live provider and media acceptance | Real provider credentials, hosted accounts, local model server or media engine installs | Verification hardening and harness merged in PR #1099 (`6fa9f4f`); [live provider acceptance report](../reports/live-provider-acceptance.md); [provider acceptance requirements](../provider-acceptance-requirements.md) | Passing text, image, speech and music run with sanitized evidence |
| #979 | Production signed releases and verified update check | Production code-signing certificate/key, trusted publisher/timestamp settings, release metadata key and hosting | Signing hooks, verification scripts, smoke tests and update-check CLI merged in PR #1002 (`5f4dd10`); [signing acceptance report](../reports/signing-acceptance.md) | Actually signed Windows artifact, authenticated Linux signature, configured update metadata and verification evidence |
| #980 | Physical Android and iOS connect-shell verification | Physical Android and iOS devices and test hosts | Connect shell, pairing/certificate-pinning code, native/unit tests and [mobile research](../research/mobile-shell-device-verification.md) | Physical-device matrix, pass/fail results, defect fixes and documented limits |
| #985 | Role-based guide final acceptance | Fresh physical machine or VM, explicit LAN address/firewall, browser trusting the test certificate, live provider | Guides in [getting started](../getting-started.md), [administrator guide](../admin-guide.md) and [operator guide](../operator-guide.md); partial clean-environment record in [deployment guide](../deployment-guide.md) | Full clean-environment walkthrough and final guide sign-off |
| #986 | Handover and support-readiness package | Owner confirmations, named subsystem owners, backup maintainers, an alternate administrator and a second reviewer | Draft [maintainer handover](../handover.md), [support model](../support.md), partial acceptance addendum and walkthrough record | Named roles, owner confirmations, external account/key inventory, second-reviewer walkthrough and closure of related external items |
| #997 | Owner/legal licence confirmations and licence metadata | Owner and legal counsel review; source-origin, IP assignment and trademark confirmations | Provisional proprietary `LICENSE`, `NOTICE`, `CONTRIBUTING.md`, [provenance register](../provenance.md), supply-chain evidence and package metadata review | Final legal wording and holder name, source-origin/IP/trademark confirmations, then remaining package metadata updates |
| #1323 / #1359 / #1360 | Managed RDS SQL Server proof, provider limits, PITR restore/deletion-reapply drill and pooled enablement gate | Approved AWS cloud account, budget and credentials for the pilot target | [Managed RDS SQL Server proof status](../reports/managed-rds-sql-server-proof-status-2027-01-01.md); [Phase 0 decision log](../design/saas-phase0-decision-log.md) `P0-RAW-5`; [SaaS architecture](../design/saas-architecture.md) §5.3.1; local container evidence #1298 (45 PASS, 0 FAIL, 1 BLOCKED), #1299 and #1325 | Moved 2027-01-02 to [SaaS implementation roadmap](../design/saas-implementation-roadmap.md) Phase 9; #1359 and #1360 are closed as deferred, not complete. Record the approved account and budget; pin the RDS SQL Server 2022 Standard build, instance class, storage/I/O limits and Multi-AZ settings; confirm RLS, `SESSION_CONTEXT` and `sp_getapplock`; confirm application logins are not table owner, `db_owner` or `sysadmin` and have no `ALTER ANY SECURITY POLICY`; run the §6 live plan with TLS required; record lock waits, deadlocks, pool results, deviations and a go/no-go recommendation; for #1359 configure 7-day PITR and 30-day daily encrypted snapshots, restore to an isolated target, validate schema/references, reapply deletion before customer access and measure RPO/RTO; leave no production infrastructure or customer data behind; keep pooled enablement disabled until the proof passes |
| #1307 | Phase 0 SaaS validation tracker and go/no-go | External #1323 managed RDS proof and the AWS account/budget it needs; owner go/no-go review | [Phase 0 decision log](../design/saas-phase0-decision-log.md); [raw-store isolation](../design/saas-raw-store-isolation.md); [raw-store pooled proof](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md); [RLS stress proof](../reports/sql-server-rls-stress-proof-2027-01-01.md); [backup validation](../reports/backup-recovery-export-deletion-validation-2027-01-01.md); [managed RDS status](../reports/managed-rds-sql-server-proof-status-2027-01-01.md) | Run #1323 managed RDS proof; complete the remaining Phase 0 conditions; record the Phase 0 go/no-go outcome with owner approval; restore a GitHub issue if repository work remains |
| C7–C10 live calendar acceptance (former #1110–#1113) | Live Google OAuth/consent, secondary-calendar sync and manual feed-subscriber import | A Google Cloud project/account and approved redirect URI, live test account, and an external calendar subscriber client | C1–C10 code, fake-provider tests, [platform calendar interoperability verification](../reports/platform-calendar-interoperability-verification.md) | Real OAuth consent/callback, live outbound and gated two-way sync, manual subscriber import/rotation, sanitized evidence; live two-way remains gated off |
| #1157–#1159 live email provider and inbox acceptance | Live Gmail/Microsoft OAuth consent, real SMTP/IMAP delivery and polling, and trusted relay/DNS authentication evidence | Real mail accounts, Google Cloud and Microsoft Entra app registrations, approved redirect URIs, and operator-configured `CronusFlow:Email:TrustedRelayAuthServIds` | Local SMTP/IMAP adapter, disabled-by-default Gmail and Microsoft Graph providers, inbound ingestion and quarantine code, fake-provider and local-server tests, and [email workflow guide](../email-workflow.md) | Real OAuth consent/callback, send/receive and deliverability, inbound polling through a real mailbox, trusted relay/DNS evidence, sanitized results; live acceptance is not recorded |
| #961 | Program: Security and trust hardening for 1.0 | Remaining child #971 (independent penetration test) | Child issues #968, #969, #970 and #972 are closed | All program acceptance is deferred with #971 |
| #962 | Program: Production reliability and independent verification | Remaining children #975, #979 and #980 | Child issues #973, #974, #976, #977 and #978 are closed | All program acceptance is deferred with the items above |
| #963 | Program: Commercial and transferability readiness | Remaining children #985, #986 and #997 | Child issues #981, #982, #983, #984, #987, #988, #989 and #990 are closed | All program acceptance is deferred with the items above |

On 2027-01-02, the remaining AWS/Azure-gated acceptance from open Phase 1
issues #1359 and #1360 moved to
[roadmap Phase 9](../design/saas-implementation-roadmap.md) and both issues
were closed as deferred, not complete. The open Phase 2 issues (#1370–#1377
and tracker #1381) have host/UI integration work and no AWS/Azure-blocking
acceptance criterion.

Dated sanitized evidence templates were created on 2026-12-28 for the
zero-cost items: [handover names](../reports/external-acceptance-handover-2026-12-28.md),
[clean-environment walkthrough](../reports/external-acceptance-clean-environment-2026-12-28.md),
[live email](../reports/external-acceptance-live-email-2026-12-28.md),
[live calendar](../reports/external-acceptance-live-calendar-2026-12-28.md) and
[live webhooks](../reports/external-acceptance-live-webhooks-2026-12-28.md).
They are placeholders, not acceptance evidence. Fill a template during a real
run, review it, and only then update the item status.

## Security and trust

### Independent penetration test (former #971)

- **External dependency:** an independent security tester and separate testing
  fee. Internal tests and design review do not satisfy this item.
- **Already delivered:** Network-mode security, RBAC, scoped service tokens,
  device pairing and pinning, MCP OAuth, encrypted vault, hash-chained audit,
  diagnostics redaction, disclosure policy in `SECURITY.md`, and the
  [security overview](../security-overview.md).
- **Remaining:** define the written engagement scope, run the independent test,
  handle findings confidentially, fix verified findings, retest and archive the
  sanitized report in `docs/reports/`. Never include secrets or customer data.
- **Current claim:** no external penetration test or security assessment report
  exists.

## Production reliability and independent verification

### Live provider and media acceptance (former #975)

- **External dependency:** real provider credentials, hosted provider accounts,
  a running local model server or optional media engine installs (with model
  weights or GPU where required).
- **Already delivered:** response-body validation for verification, 24-hour pass
  expiry, startup gating, stale-route handling, and the opt-in sanitized harness
  `scripts/live_provider_acceptance.py` with tests and operator procedure. See
  the [live provider acceptance report](../reports/live-provider-acceptance.md).
- **Remaining:** run `scripts/live_provider_acceptance.py --require-all` with
  real credentials for text, image, speech and music; record date, commit,
  provider/model, endpoint/protocol, parameters, pass/fail, latency and usage in
  sanitized evidence. Skipped runs do not satisfy this item.
- **Current claim:** live acceptance has not run. Automated tests use stubs and
  fake engines.

### Production signed releases and update check (former #979)

- **External dependency:** production Windows code-signing certificate and
  password, trusted timestamp/publisher configuration, release signing key
  custody, and hosted signed update metadata. Keys and secrets must stay outside
  the repository.
- **Already delivered:** opt-in archive ECDSA P-256 and Windows Authenticode
  hooks, `scripts/sign_release.py`, `scripts/verify_release.py`, unsigned-build
  markers, release-signing smoke jobs with ephemeral test credentials, and the
  explicit `CronusFlow.App update check` CLI. See the
  [signing acceptance report](../reports/signing-acceptance.md).
- **Remaining:** sign real release artifacts, configure trusted
  publisher/timestamp settings, publish signed metadata, run verification on the
  real artifacts, and record the evidence. Deferred follow-ups named in the
  signing acceptance report (Settings UI card, diagnostics bundle entry,
  background check) also remain open with this item; they did not satisfy the
  gating external acceptance.
- **Current claim:** no production signing certificate or trusted update
  metadata is configured; local builds remain marked `unsigned-local-build`.

### Platform calendar live Google and subscriber acceptance (C7–C10)

- **External dependency:** a Google Cloud project/account with an approved
  redirect URI and live test calendar, plus an external calendar subscriber
  client. No live Google credentials were used in the repository tests.
- **Already delivered:** C1–C10 code, deterministic fake-provider coverage,
  managed runtime vault wiring in `f8c78d8`, and the
  [interoperability verification report](../reports/platform-calendar-interoperability-verification.md).
- **Remaining:** run real OAuth consent/callback, create/bind the app-created
  secondary calendar, test one-way and gated two-way sync, import a live feed
  into an external calendar client, and record sanitized evidence. Live two-way
  sync stays disabled until C9 live verification and explicit approval.
- **Current claim:** live Google OAuth, secondary-calendar sync, live vault
  restart and manual subscriber import are not verified. Automated tests use the
  deterministic fake provider and local HTTP checks.

### Live email provider and inbox acceptance (#1157–#1159)

- **External dependency:** real Gmail and Microsoft 365 mailboxes, Google Cloud
  and Microsoft Entra app registrations with approved redirect URIs, a local
  SMTP/IMAP server where used, and operator-configured trusted relay authserv
  ids. No live mail credentials were used in the repository tests.
- **Already delivered:** local SMTP/IMAP adapter, disabled-by-default Gmail and
  Microsoft Graph OAuth providers with vault-only tokens, inbound polling and
  quarantine, human-approved send outbox, inbound workflow triggers, fake
  provider/local fake-server tests, and the [email workflow guide](../email-workflow.md).
- **Remaining:** run real OAuth consent/callback and send/receive cycles, verify
  actual deliverability and inbound polling, confirm SPF/DKIM/DMARC and trusted
  relay evidence with a real receiving path, and record sanitized evidence.
- **Current claim:** live Gmail, Microsoft Graph, SMTP/IMAP deliverability,
  trusted-relay DNS authentication and real mailbox inbound acceptance are not
  verified. Automated tests use deterministic fakes and local servers.

### Physical Android and iOS verification (former #980)

- **External dependency:** physical Android and iOS devices, plus a test host
  with test certificates. Emulators or simulators may supplement but cannot
  replace physical sign-off.
- **Already delivered:** Capacitor connect shell, QR/manual pairing, certificate
  pinning, revocation/rotation behavior, native/unit tests and the
  [mobile shell device verification research](../research/mobile-shell-device-verification.md).
- **Remaining:** run the physical-device matrix for launch/probe, QR
  allow/deny/cancel, manual link, one-time code, pairing success/failure, pinned
  navigation, API/page loads, iOS SSE, certificate mismatch rejection and
  rotation/re-pairing. Fix defects and record device/OS/build/tool versions and
  explicit limits.
- **Current claim:** physical-device verification is not recorded.

## Commercial and transferability readiness

### Role-based guide final acceptance (former #985)

- **External dependency:** a fresh physical machine or VM, an explicit LAN
  address with firewall rule, HTTPS UI sign-in in a browser that trusts the test
  certificate, and a live provider for the provider walkthrough.
- **Already delivered:** getting-started, administrator and operator guides;
  documentation index and link checker; compatibility/changelog policy; partial
  clean-environment walkthrough on a Windows workstation in an isolated
  temporary root, recorded in the
  [deployment guide](../deployment-guide.md#acceptance-record-2026-12-24-partial).
- **Remaining:** complete the full clean-environment checklist and record final
  guide acceptance. The partial walkthrough used loopback and a stub runtime,
  not a fresh VM or live provider.

### Handover and support-readiness package (former #986)

- **External dependency:** owner confirmations and named people: subsystem
  owners, backup maintainers, an alternate repository administrator, and a
  second reviewer. It also needs the external account/key inventory, domain/DNS
  and brand asset confirmations, and closure of the related external items
  above.
- **Already delivered:** draft [maintainer handover](../handover.md),
  [support model](../support.md), ownership roles table, release checklist,
  incident/support escalation, known risks, decision index and the partial
  clean-environment addendum.
- **Remaining:** record the missing names, owner confirmations and inventory;
  complete a second-reviewer handover walkthrough; keep the package marked draft
  until those external inputs are recorded.

### Owner/legal licence confirmations and metadata (former #997)

- **External dependency:** owner and legal counsel review, plus provenance and
  IP confirmations from the owner and contributors.
- **Already delivered:** provisional proprietary policy direction and documents
  (`LICENSE`, `NOTICE`, `CONTRIBUTING.md`, [provenance register](../provenance.md),
  `docs/provenance-assets.json`), supply-chain evidence, and the recorded
  pending review items.
- **Remaining:** confirm the copyright-holder legal name and final wording;
  complete legal review of `LICENSE`, `NOTICE` and the CLA-style agreement;
  confirm contributor/contractor IP assignment and AI-assisted provenance;
  confirm native pinning source origin or retain required attribution; confirm
  authorship/chain of title and trademark clearance; review provider/model and
  runtime bundle terms. After confirmation, update remaining package licence
  metadata and related tests/supply-chain expectations. Do not publish packages
  with conflicting metadata.
- **Current claim:** these documents are not legal advice, clearance or a legal
  opinion.

## Program trackers moved with the external items

The program umbrella issues and the Phase 0 tracker remain useful history, but
their remaining acceptance criteria all depend on the external items above, so
they are tracked here with the child items.

- **#961 Program: Security and trust hardening for 1.0** — completed children:
  #968, #969, #970, #972. Deferred child: #971.
- **#962 Program: Production reliability and independent verification** —
  completed children: #973, #974, #976, #977, #978. Deferred children: #975,
  #979, #980.
- **#963 Program: Commercial and transferability readiness** — completed
  children: #981, #982, #983, #984, #987, #988, #989, #990. Deferred children:
  #985, #986, #997.
- **#1307 Phase 0: Track SaaS architecture validation and go/no-go** —
  dependent on #1323 and the AWS account/budget it needs. The decision log and
  proof reports record the completed Phase 0 outcomes and remaining conditions;
  the Phase 0 owner go/no-go outcome is not recorded. This closure is not a
  completion claim.

## Internal remediation and zero-paid backlog (2026-12-28)

The evaluation remediation and zero-paid backlog stay in the GitHub issue
tracker because they need repository code, tests and documentation only, not
external input.

- Maintainability: #1124–#1127 (calendar and Python helper splits) are complete.
- Zero-paid implementation: #1128 (Operations integration secrets to the
  managed vault), #1132 (Google Calendar host configuration) and #1135 (calendar
  routes in the application OpenAPI contract) are complete.
- Design spikes: #1129, #1130 (report triggers), #1131 (dated source records),
  #1133 (email integration) and #1134 (read-only databases) are closed. Their
  approved design records and implementation children below are complete in
  `main`; live external acceptance remains tracked in the register above.

These issues are repository work, not part of the external-dependency register,
and do not close any listed external item.

### Spike implementation status (2026-12-28)

All 24 child implementation issues have implementations in this batch; local
real-server verification for the two optional database adapters passed on
2026-12-28 against PostgreSQL 16.16 and SQL Server 2022 containers. #1162
(PostgreSQL) and #1163 (SQL Server) are implemented after the owner approved the
driver/parser dependencies and a narrow exception for the proprietary SNI
runtime on 2026-12-28. Deterministic adapter
and host tests cover policy, pinning/TLS options, pooling, error mapping and
lifecycle; opt-in local integration tests are documented in `dotnet/README.md`,
passed against the local containers, and skip unless operator-supplied servers
are configured. Live external database acceptance remains external evidence
and is not claimed. The parent
design issues #1130, #1131, #1133 and #1134 are closed in the tracker; their
implementations are in `main`, and production acceptance remains separate.

- **#1129 Generic platform webhooks**: design record
  [platform webhooks](../design/platform-webhooks.md) approved; #1129 and
  #1142–#1145 are complete (event catalogue/subscriptions, signed outbound
  delivery/retries, inbound receiver/triggers and management UI).
- **#1130 Scheduled and triggered report generation**: design record
  [scheduled and triggered report generation](../design/report-generation-triggers.md)
  approved; #1146–#1149 are complete (trigger provenance/idempotency/retention,
  Operations rule action, workflow `report.generate` step and Reporting UI/API
  trigger status).
- **#1131 Dated source records for calendar overlays**: design record
  [dated source records](../design/dated-source-records.md) approved; #1150–#1153
  are complete (project milestones and target dates, approval due metadata,
  report schedule occurrences and calendar read-only overlays).
- **#1133 Email integration foundation**: design record
  [email integration foundation](../design/email-integration.md) approved;
  #1154–#1159 are complete (connections/vault, drafts/approval/send outbox,
  local SMTP/IMAP, Gmail, Microsoft Graph and inbound ingestion/triggers).
  Live email acceptance remains in the external register above.
- **#1134 Read-only database connectivity**: design record
  [read-only database connectivity](../design/read-only-databases.md) approved;
  #1160, #1161, #1164 and #1165 are complete (connection/saved-query foundation,
  read-only SQLite adapter/runner, `database.query` workflow step and saved-query
  reporting providers). #1162 PostgreSQL and #1163 SQL Server are implemented in
  this batch with parser-backed SQL validation, pinned TLS destinations, catalog
  checks rejecting views, deterministic adapter/host tests and opt-in local
  integration tests that passed on 2026-12-28 against PostgreSQL 16.16 and SQL
  Server 2022 containers with trusted TLS (skipped without operator-supplied
  servers); live external database acceptance is not claimed.

## Rules for updating this register

1. Do not mark an item complete without the external evidence named in its
   original acceptance criteria.
2. Put sanitized evidence in the linked report before changing its status here.
3. Update the docs index or related guides when a claim changes.
4. Reopen or create a GitHub issue when external input becomes available and
   repository work is needed to close the remaining acceptance criteria.
