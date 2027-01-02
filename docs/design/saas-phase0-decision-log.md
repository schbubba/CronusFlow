# SaaS Phase 0 decision log

> **Status:** Decision log, updated 2027-01-01.
> Raw-store, identity, billing, residency, account, cost, security, legal and
> support outcomes are approved or deferred as shown in §4. Other answers remain
> proposed unless the approval record says otherwise. This log is the canonical
> tracker for the six decisions from the
> [raw-store isolation decision](saas-raw-store-isolation.md) §6, the roadmap
> criterion 3 boundary record and the additional Phase 0 decisions. Approval
> work began on 2026-12-31; due dates follow the Phase 0 plan.

Related records: [raw-store isolation decision](saas-raw-store-isolation.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[SaaS security model](saas-security-model.md),
[SaaS domain model](saas-domain-model.md),
[SaaS commercial model](saas-commercial-model.md),
[SQL Server RLS stress proof](../reports/sql-server-rls-stress-proof-2027-01-01.md),
[SQL Server pooled raw-store slice proof](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md),
[backup, recovery, export and deletion validation](../reports/backup-recovery-export-deletion-validation-2027-01-01.md),
[Organization collation audit](organization-sqlserver-collation-audit.md)
and [managed RDS proof status](../reports/managed-rds-sql-server-proof-status-2027-01-01.md).

## 1. How to use this log

- Each entry has one proposed or approved answer, one accountable owner,
  separate approvers or delivery partners, and one due date.
- **Scope:** answers apply to hosted mode only unless an entry says otherwise.
  Self-hosted retention, backup and project archive behavior stay unchanged
  unless a separate approved change alters them.
- The accountable owner records the outcome as **Approved**, **Rejected** or
  **Deferred**, with the date, a named person and an evidence link.
- Record the named person in the `Named owner` field when the decision is made.
- For `P0-RAW-6`, record `schbubba` as the interim split owner if no separate
  security lead is named.
- Late decisions follow the gate rule in §3.

## 2. Decision log

### P0-RAW-1 — `service_connections` ownership

- **Accountable owner:** Security architecture owner
- **Approvers / delivery partners:** Platform engineering lead (delivery)
- **Due date:** 2027-01-08
- **Status:** Approved on 2026-12-31
- **Approved answer:** Make every hosted connection owned by one organization.
  Add `organization_id NOT NULL`. Remove the global owner-only model from
  hosted mode. Keep account-shared connections out of scope unless a later
  approved decision adds an explicit share-grant model. Self-hosted keeps
  current behavior.

### P0-RAW-2 — Retention and export scope for diagnostics and operational history

- **Accountable owner:** Product owner
- **Approvers / delivery partners:** Privacy/legal owner (approval), data
  platform lead (technical delivery)
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01
- **Approved answer:** In hosted mode, delete diagnostics after 30 days and
  cap them at 50,000 rows per organization. Self-hosted keeps the current
  per-store cap. Delete expired run leases after 24 hours and idempotency rows
  after 24 hours. Delete expired or revoked sessions, API tokens and
  service-identity tokens after 30 days. Delete used or expired pairing codes
  after 7 days. Keep OAuth/MCP cleanup as is: authorization codes and
  delegations 1 hour after expiry or revocation; MCP tokens 1 day after expiry
  or revocation. Export customer business data, files, artifact history, QA,
  batches and the customer audit subset. Exclude credentials and secrets, raw
  diagnostics, leases and idempotency rows from customer export. Deletion must
  remove all of them.
- **Conditions:** Hosted mode only; self-hosted keeps the current per-store cap
  and current behavior. Retention jobs must record counts and failure evidence.
  Deletion follows `P0-DEL-1` and removes excluded operational/secret rows too.
  Legal/privacy confirmation remains part of the `P0-LEGAL-1` counsel review;
  backup and restore validation is recorded under `P0-RAW-4` (#1305).

### P0-RAW-3 — Project archive exclusions

- **Accountable owner:** Conductor/project domain owner
- **Approvers / delivery partners:** Backup and restore owner (delivery)
- **Due date:** 2027-01-13
- **Status:** Approved on 2027-01-01
- **Approved answer:** In hosted mode, include `artifact_decisions`,
  `artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, the
  four `qa_*` tables, `batches` and `batch_runs` in `ProjectBackup`. Keep
  `diagnostic_occurrences`, `run_leases` and
  `project_subresource_idempotency` excluded as transient or operational data.
  On overwrite restore, delete every project-scoped row in the included tables
  and delete stale `run_leases` and `project_subresource_idempotency` rows.
  Leave `diagnostic_occurrences` live and untouched, as the current design
  intends; diagnostic retention handles those rows. Add format compatibility
  tests for old and new archives. Self-hosted project backup stays unchanged
  unless a separate approved change adopts the same fix.
- **Conditions:** Hosted mode only. The 23 included tables are the existing 13
  archive tables plus `artifact_decisions`, `artifact_ratings`,
  `artifact_revisions`, `artifact_active_versions`, `qa_reports`,
  `qa_judgments`, `qa_calibrations`, `qa_reviews`, `batches` and `batch_runs`.
  Excluded: `diagnostic_occurrences`, `run_leases` and
  `project_subresource_idempotency`. Add old/new archive compatibility tests
  and overwrite-restore tests before closing implementation evidence.

### P0-RAW-4 — Backup and recovery level

- **Accountable owner:** Operations/infrastructure owner (interim: `schbubba`)
- **Approvers / delivery partners:** Product owner (approves service targets)
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01
- **Approved answer:** Use managed SQL Server point-in-time recovery
  (restore to a chosen moment) with a 7-day window at pilot, plus daily
  encrypted snapshots kept for 30 days. PostgreSQL uses equivalent provider
  backup/PITR when selected as the option; SQLite uses file snapshots and is
  not the pooled default. Keep per-organization logical export as a separate
  restore option; it does not replace provider backup. Pilot target: recovery
  point objective (RPO) 15 minutes and recovery time objective (RTO) 8 hours.
  Review tighter targets before paid GA. The separate tenant tier uses the
  same baseline with per-tenant restore. Self-hosted backup stays unchanged.
- **Conditions:** Hosted mode only. Provider backup/PITR configuration and a
  measured managed restore drill remain blocked by the external AWS account/
  budget dependency in #1323; remaining acceptance moved to
  [SaaS roadmap](saas-implementation-roadmap.md) Phase 9 (#1359/#1360 closed as
  deferred); RPO/RTO are planning targets until measured.
  Managed backup/PITR copies may retain deleted data until expiry; restoring a
  backup must reapply the `P0-DEL-1` deletion list or an idempotent purge
  before customer access. Per-organization logical export does not replace
  provider backup. Hosted `.sfexport`, `DeletionJob` and module purge
  contracts remain Phase 1/3/6 work.
- **Evidence:** [Issue #1305](https://github.com/schbubba/CronusFlow/issues/1305);
  [backup, recovery, export and deletion validation](../reports/backup-recovery-export-deletion-validation-2027-01-01.md).
  Local validation ran 63 backup tests (27 focused) with 0 failures; hosted
  export/deletion jobs are now in `main` (#1355–#1358), and managed RDS
  PITR/restore drill is in [SaaS roadmap](saas-implementation-roadmap.md)
  Phase 9.

### P0-RAW-5 — Target SQL Server default, options and managed limits

- **Accountable owner:** Platform engineering lead (interim: `schbubba`)
- **Approvers / delivery partners:** Operations owner (managed service limits)
- **Due date:** 2027-01-08
- **Status:** Approved on 2026-12-31
- **Approved answer:** Use Amazon RDS for Microsoft SQL Server 2022 Standard
  Edition (major version 16.0, compatibility level 160) as the managed hosted
  SQL Server default for the proof and initial single-region pilot in AWS
  `us-east-1`. The approved pilot stack and limits are in
  [SaaS architecture](saas-architecture.md) §5.3.1: Multi-AZ RDS
  `db.m6i.xlarge`, 100 GiB encrypted storage with a 1 TiB cap, separate
  platform identity and tenant data databases, S3 with SSE-KMS, Secrets
  Manager with KMS, ACM/ALB with WAF and Shield, and ECS Fargate. Keep
  PostgreSQL as the pooled option with forced RLS, transaction-local settings
  and its own live proof; keep SQLite as the self-hosted default and
  single-tenant or dedicated option. Use RDS PITR with a 7-day pilot window;
  final backup retention is recorded under `P0-RAW-4`. This removes `P0-RAW-5` as a
  decision blocker for proof issues #1298 and #1299. Managed RDS validation
  needs an approved cloud account and budget; the exact RDS build and
  provider storage/I/O maxima are blocked until that account is available and
  must be pinned in the proof report.
- **Conditions:** Pilot and proof only; no production infrastructure or
  customer data. Single-region pilot; initial production region/residency
  direction is recorded under `P0-REG-1` (#1300), subject to DPA and counsel
  wording. Cost-model assumptions are recorded under `P0-COST-1` (#1303);
  final prices and limits remain `P0-COM-2`. Backup retention beyond the
  7-day PITR pilot window is recorded under `P0-RAW-4` (#1305). A change to provider, region, edition, tier, collation
  or pilot caps needs a decision-log update and a rerun of the relevant proof.
- **Proof evidence (2026-12-31):** [SQL Server EF module viability
  report](../reports/sql-server-ef-module-viability-2026-12-31.md) (#1299).
  Local proof passed 46 checks on a disposable SQL Server 2022 Standard
  container; it records conditional-go findings, blockers and the managed
  RDS proof still blocked. This is proof evidence only, not a change to the
  `P0-RAW-5` approval or the Phase 0 go/no-go outcome.

### P0-RAW-6 — Owner for the hosted security and connection storage split

- **Accountable owner:** Engineering delivery owner
- **Approvers / delivery partners:** Product owner (approves assignment),
  security architecture owner (split owner), platform engineering lead
  (delivery owner)
- **Due date:** 2027-01-06
- **Status:** Approved on 2026-12-31
- **Approved answer:** Record `schbubba` as the interim security architecture
  owner and split owner for the hosted `SecurityStore` and `ConnectionStore`
  split. The platform engineering lead is the delivery owner. Replace the
  interim owner when a separate security lead is named. The split design and
  implementation still need separate approval before hosted cutover.

### D-SaaS-RAW-1 — Hosted `app.db` and `runs.db` boundary

- **Accountable owner:** Security architecture owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead (delivery)
- **Due date:** Phase 0 roadmap criterion 3
- **Status:** Approved on 2026-12-31
- **Approved answer:** Split hosted raw storage by data class, not by the
  legacy SQLite files. Place the 9 platform identity and authorization
  projection tables from `app.db` in the platform identity store outside
  tenant RLS. Place the 12 organization security and connection tables from
  `app.db` and all 26 `runs.db` tables in the tenant data store under a direct
  non-null `organization_id` and tenant RLS. Keep current store classes and
  code ownership. Do not split them further or move a table without a separate
  approved boundary decision. Self-hosted `app.db` and `runs.db` stay
  unchanged. See the [raw-store isolation decision](saas-raw-store-isolation.md)
  §2 and §8.

### P0-LAUNCH-1 — Hosted module launch order

- **Accountable owner:** Platform engineering lead (interim: `schbubba`)
- **Approvers / delivery partners:** Security architecture owner, product
  owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01
- **Approved answer:** Use progressive hosted enablement. Launch order and
  gates are: (1) Organization/account, identity, members, roles and settings
  only after Phase 1/2, the #1323 managed RDS proof, the #1315 collation
  audit and the Organization SQL Server pooled proof pass; (2) projects,
  workflows, runs, artifacts, QA and batches (the raw `runs.db` slice) only
  after the #1298 raw-store pooled proof, export/deletion validation and RLS
  stress proof pass; (3) workforce, operations, reporting, calendar, email,
  webhooks and read-only databases only after each module's SQL Server port,
  RLS/role proof, backup/export/deletion checks and security review pass.
  Enterprise SSO/SCIM and dedicated options stay after Phase 7 approval.
  Every hosted module area is disabled by default and fails closed until its
  proof, security review and required approvals pass; no area launches on the
  strength of another area's proof. Customer communication: hosted UI and
  status documentation show only enabled module areas, disabled areas return
  a stable feature-disabled/404 response, and each wave is announced before
  release without promising unproven modules. Self-hosted SQLite and
  single-tenant/dedicated paths stay unchanged and are not blocked by a
  disabled hosted area. The owner re-reviews after the first two waves and
  records changes in this log.

### P0-PILOT-1 — Dedicated hosted pilot before pooled GA

- **Accountable owner:** Product owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead, operations
  owner
- **Due date:** 2027-01-15
- **Status:** Deferred on 2027-01-01
- **Deferred answer:** Do not run a separate dedicated hosted pilot before
  pooled MVSR. Reason: there is no validated paid design-partner demand yet,
  and the track adds 8–14 person-months plus fork and operational risk before
  the pooled path is proven. Keep the [roadmap](saas-implementation-roadmap.md)
  §12 track as an optional later offer only if a design partner commits to a
  paid engagement, the required Phase 0/1/2/partial 4/minimal 5/8 gates, an
  exit plan and the 8–14 person-month additional budget are approved. Revisit
  the decision after pooled pilot evidence or a design-partner commitment.
  This does not change the pooled critical path, Phase 0 go/no-go criteria,
  external dependencies or support staffing assumptions.

### P0-PG-1 — PostgreSQL pooled option parity

- **Accountable owner:** Platform engineering lead (interim: `schbubba`)
- **Approvers / delivery partners:** Security architecture owner
- **Due date:** 2027-01-15
- **Status:** Deferred on 2027-01-01
- **Deferred answer:** PostgreSQL stays unavailable as a pooled option. The
  existing `CronusFlowPostgreSqlSchemaRunner.cs` initializes modules through
  the shared initializer with a session advisory lock, but live PostgreSQL
  provider tests are optional and skip by default (`PostgresFact` in
  `PersistenceTestSupport.cs`), and no forced RLS, transaction-local tenant
  settings, non-owner application role or pooler transaction-boundary proof is
  recorded. Gate before offering pooled PostgreSQL: a live proof with forced
  RLS, transaction-local settings (`SET LOCAL`), a non-owner application role,
  pooler transaction boundaries, tenant isolation on all covered tables,
  context reset on normal/exception/cancellation paths, concurrent schema
  initialization, backup/export/deletion assumptions and a parity comparison
  with SQL Server. Skipped optional tests do not count as evidence; add a
  dedicated live PostgreSQL CI or documented proof environment if the option
  is selected. Planning estimate: 2–4 person-days for an initial live
  representative proof and 10–20 person-days for the remaining module stores
  port, Low–Medium confidence, excluding shared control-plane work. SQLite
  stays the self-hosted and single-tenant/dedicated option; SQL Server stays
  the default. Follow-up if selected: Phase 3 live proof gate and Phase 4
  dedicated PostgreSQL proof environment.

### P0-COM-1 — Commercial packaging, provider-key and grace policy

- **Accountable owner:** Product/commercial owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead, legal/privacy
  owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01
- **Approved answer:** Use a small hosted plan catalog (entry, team, business)
  with monthly and annual billing intervals; numeric prices, trial length,
  included limits and overage rates remain `P0-COM-2`. Use account-level
  subscriptions with self-service signup, trial, provider-hosted checkout,
  upgrade/downgrade and cancellation. Allow customer-provided provider keys
  only on paid Team and Business plans, not on Entry or trial; store them per
  organization in the hosted vault/Secrets Manager, never export them, and
  treat provider usage as customer-controlled cost. Pooled AI usage is
  recorded in the metered usage ledger; overage billing stays disabled until
  measured cost data and rates are approved under `P0-COM-2`. Plan-gate seats,
  organization/project count, storage, concurrency, AI budget/usage and
  advanced features; never gate audit, basic RBAC, human-only approvals, tenant
  isolation, export or deletion. Cancellation takes effect at period end;
  failed payment enters the provider retry window, then a 7-day grace period
  with read/export available and new expensive work blocked, then suspension.
  Suspension never deletes data. No self-service refunds at launch;
  sales-assisted credits/refunds require an audited commercial exception, and
  final refund/credit terms remain subject to `P0-LEGAL-1` counsel review.

### P0-COM-2 — Initial prices, trial length, limits and overage rates

- **Accountable owner:** Product/commercial owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead (cost),
  operations owner
- **Due date:** 2027-01-15
- **Status:** Deferred on 2027-01-01
- **Deferred answer:** The initial plan names and prices, trial length,
  included limits, overage rates, annual discount, final refund/credit terms
  and final grace-period values are deferred until the named owner approves
  them using the hosted cost model. Gate: `P0-COST-1` evidence is linked in
  this log and the named owner records approved values with a date. Revisit
  date: by 2027-01-15, or earlier when the named owner records approved
  values. The cost model evidence is recorded 2027-01-01 in
  [hosted cost model](../reports/hosted-cost-model-2027-01-01.md) under
  `P0-COST-1`; numeric values remain deferred until that approval. No
  published price list, trial duration or overage billing before that
  approval. The interim policy in `P0-COM-1` applies; cost-model assumptions
  remain planning assumptions and are not a pricing commitment.

### P0-DEL-1 — Customer deletion cooling-off and evidence policy

- **Accountable owner:** Data platform/security owner (interim: `schbubba`)
- **Approvers / delivery partners:** Product owner, legal/privacy owner
  (`P0-LEGAL-1`)
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (interim policy until `P0-LEGAL-1`
  counsel review)
- **Approved answer:** Use a 30-day cooling-off and export window after
  customer cancellation or an approved deletion request. The organization
  enters `terminating` during the window: read/export only, no new work, and
  the customer may cancel the deletion request. Export is offered and verified
  before deletion; suspension alone never deletes data. At the end of the
  window the deletion job uses module-owned purge contracts to delete data,
  files, objects and secrets, then verifies references, object-prefix
  emptiness, schema rows and the audit trail and writes a deletion certificate
  to platform metadata. The certificate records deletion id, account and
  organization ids, request/approval/completion timestamps, policy version,
  scope and count reconciliation by category without customer content,
  verification results and hash, job/operator ids and the backup expiry
  schedule. Authorized account owners and platform operations may read the
  certificate; retain it for 7 years unless `P0-LEGAL-1` counsel review sets
  another legal period.
  Retain only minimal billing/financial records required by provider terms and
  law (target 7 years where tax/accounting applies), never customer business
  content. Encrypted provider backups/PITR copies (7-day PITR and 30-day daily
  encrypted snapshots approved under `P0-RAW-4`/#1305) may keep deleted data
  until expiry; restoring a backup must reapply the deletion list or
  idempotent purge before customer access. Diagnostic/operational retention
  and export scope are recorded under `P0-RAW-2`; backup/restore validation is
  recorded in the [validation report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md)
  under #1305/P0-RAW-4, while hosted lifecycle implementation/tests remain
  Phase 1/3/6; `P0-LEGAL-1` counsel review must confirm terms before paid
  launch.
- **Phase 1 follow-up:** add `DeletionJob` state, module purge contracts,
  deletion certificate/platform metadata storage, verification checks and
  backup-deletion reconciliation to `CronusFlow.Platform` work.
- **Phase 6 follow-up:** add customer self-service and support-assisted export,
  deletion request/cancel during cooling-off, status display and authorized
  certificate access in the hosted UI/API.

### P0-ID-1 — Customer and platform identity provider selection

- **Accountable owner:** Product/security owner (interim: `schbubba`)
- **Approvers / delivery partners:** Security architecture owner, platform
  engineering lead
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (selection direction only)
- **Approved answer:** Use WorkOS AuthKit as the preferred hosted customer
  identity provider for OIDC Authorization Code + PKCE, MFA/passkeys and a
  later enterprise SSO/SCIM path. Keep Auth0 as the fallback if contracting,
  support or feature terms fail review. Do not select Clerk (inadequate
  regional residency option in the evaluation) or Microsoft Entra External
  ID (inbound SCIM gap in the evaluation) for this launch. Keep platform
  operator identity on a separate workforce OIDC identity provider with
  mandatory MFA; customer sessions never authenticate platform routes.
  Enforce MFA through the identity provider and check it at admission for
  platform operators and account owners; other privileged account roles use
  policy enforcement. SAML 2.0 SSO and SCIM 2.0 stay Phase 7 options requiring
  a separate approval; SCIM group mapping must be explicit and never exceed
  the built-in role model. Identity claims are only an authentication input:
  organization/account access still requires a recorded membership/role.
- **Conditions:** Selection direction only; no vendor account, contract,
  dependency or data processing is approved. Confirm current pricing, MFA
  behavior, session revocation, webhook/admin API terms, DPA, subprocessors,
  data locations and security evidence before contracting or implementation.
  Vendor follow-up owner is `schbubba` (interim product/commercial owner)
  with security architecture and legal/privacy review. Evidence:
  [identity, billing and residency evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md).

### P0-BILL-1 — Billing provider and merchant-of-record role

- **Accountable owner:** Product/commercial owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead, legal/privacy
  owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (selection direction only)
- **Approved answer:** Use Paddle as the preferred merchant of record behind a
  provider-neutral billing adapter. Use provider-hosted checkout so card data
  never reaches CronusFlow; the provider handles tax, invoices and seller-of-
  record obligations for the supported markets. CronusFlow remains the source
  of truth for entitlements and reconciles provider webhooks/state. Keep
  Stripe Managed Payments with Metronome as the fallback if combined MoR/tax
  and usage-metering terms pass review; standard Stripe Billing is not a
  merchant of record and is not selected. Do not use Lemon Squeezy because
  of its announced shutdown. Subscriptions are account-level; monthly and
  annual intervals follow `P0-COM-1`. No self-service refunds at launch;
  sales-assisted credits/refunds need an audited exception. Final refund,
  credit, cancellation and grace terms remain subject to `P0-LEGAL-1` legal
  review; numeric prices, trial length, limits and overage rates remain
  `P0-COM-2`.
- **Conditions:** Selection direction only; no vendor account, contract,
  dependency or production checkout is approved. Obtain current MoR fee
  schedule, target-country tax/payment coverage, payout/currency terms,
  customer portal, invoice export, webhook/reconciliation behavior, refund/
  dispute handling, DPA and subprocessor locations before pricing or
  implementation; include those fees in the cost model before `P0-COM-2`
  approval. Evidence:
  [identity, billing and residency evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md).

### P0-REG-1 — Initial single-region customer data residency and backup disclosure

- **Accountable owner:** Security architecture owner (interim: `schbubba`)
- **Approvers / delivery partners:** Product owner, legal/privacy owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (planning direction; legal wording pending)
- **Approved answer:** Keep the initial hosted customer data plane in one AWS
  region, `us-east-1`, for the pilot and initial launch scope. Keep RDS,
  S3 objects, KMS keys, Secrets Manager secrets and provider backups/PITR in
  that region under the `P0-RAW-5` assumptions. `data_region` is immutable
  after provisioning unless a separate migration decision is approved.
  Disclose that identity/billing vendor metadata, support tooling and vendor
  backups may be processed or stored outside `us-east-1` under the DPA and
  subprocessor list. Make no EU, UK, Canadian or other regional residency
  promise at launch. Future regional pools or dedicated regions need a
  separate decision, cost model, proof and contract. Cross-border support
  access follows the DPA and audited support-access policy; no unconsented
  operator access.
- **Conditions:** Planning direction only; no production infrastructure or
  customer data is approved. Counsel must review the privacy notice, DPA,
  subprocessor list and residency wording before paid launch (`P0-LEGAL-1`).
  Never claim broad residency or compliance certification without evidence.
  Evidence:
  [identity, billing and residency evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md).

### P0-ACCT-1 — Account roles, billing unit, metadata visibility and ownership transfer

- **Accountable owner:** Product/security architecture owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead, operations/
  support owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (design direction; self-service transfer post-MVSR)
- **Approved answer:** The customer account is the commercial and membership
  container; the organization remains the tenant and business-data boundary.
  Use account-level subscriptions in MVSR. An account may hold one or more
  organizations in MVSR (the UI may start with the primary organization, but
  the data model supports multiple); the usage ledger records an optional
  organization breakdown. Account roles: `account_owner` manages membership,
  organization links, subscription/billing and account lifecycle and requires
  MFA; `account_admin` manages membership and organization links and needs MFA
  by policy; `account_billing` manages subscription, payment methods,
  invoices and billing usage, needs MFA by policy, and cannot read organization
  business data or change membership unless also owner/admin; `account_member`
  views permitted account metadata/usage without admin or billing changes. No
  account role grants organization business-data access; an explicit
  organization role/ownership grant is always required. Among customer users,
  only account roles see account metadata (legal/billing profile, billing
  contact, subscription/invoices, account members and linked organizations);
  organization members without an account role see no account metadata;
  platform roles remain governed by the domain model §3.1 and support-access
  rules. Ownership transfer is a
  platform-assisted explicit runbook from MVSR launch, not self-service:
  changing `account_owner` requires the current owner's request (or a
  documented platform policy if the owner is unavailable), acceptance and
  verification of an active account member, audit records and a last-owner
  guard; moving an organization between accounts requires both account owners'
  and the organization owner's recorded consent, an active target account, no
  pending provisioning/deletion, unchanged organization ID and data/history,
  an `AccountOrganization` update, lifecycle/audit records in both accounts
  and provider-handled billing delta (audited commercial exception if needed).
  Self-service transfer is deferred until after MVSR. Break-glass is only for
  imminent outage or data loss: two platform operator approvals
  (`platform_owner` plus another), strict reason, automatic expiry, read-only
  default and mandatory post-incident review; it is never used for routine
  transfers or to bypass customer consent. Phase 1 follow-up: account models,
  transfer request/event fields and operator runbook. Phase 2 follow-up:
  account role/MFA/consent enforcement and APIs. Phase 6 follow-up:
  customer-facing transfer status. No production code or schema is added now.
- **Conditions:** Legal review of transfer/consent terms remains `P0-LEGAL-1`;
  organization business data is never copied by a transfer; no account
  sharing or impersonation. Evidence: [domain model](saas-domain-model.md)
  §3.2 and §9, decision `P0-ACCT-1`.

### P0-SEC-1 — Hosted threat model update and pooled no-go criteria

- **Accountable owner:** Security architecture owner (interim: `schbubba`)
- **Approvers / delivery partners:** Product owner, platform engineering lead
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (planning gates; controls not implemented)
- **Approved answer:** Keep existing threats T1–T16 and add T17–T22 to the
  [security model](saas-security-model.md) §6 for identity-provider/OIDC
  compromise, billing/MoR tampering or data handling, residency/subprocessor/
  backup exposure, account ownership transfer, support/SLA key-person gap and
  legal/licence/terms failure. All new controls are Proposed until verified.
  Adopt the pooled no-go criteria in
  [security and support review](../reports/phase0-security-legal-support-review-2027-01-01.md)
  §2: pooled hosted mode stays disabled on any isolation/RLS/context failure,
  unresolved managed or PostgreSQL proof blocker, missing module proof/
  review, restore/export/deletion exposure or gap, open Critical/High finding
  or required untested control, unresolved DPA/residency/vendor terms, missing
  consent/audit/last-owner safeguards, unfunded or undocumented hosted support,
  or missing legal review/false compliance claim.
- **Conditions:** No control is claimed as implemented or passed. Security
  evidence, independent testing and all launch gates in security model §7.3
  must be recorded before launch. #1323 remains honestly blocked; no managed
  RDS proof exists yet.

### P0-LEGAL-1 — Legal, licence, terms, DPA and compliance scope

- **Accountable owner:** Product owner (interim: `schbubba`)
- **Approvers / delivery partners:** Legal/privacy counsel (external),
  security architecture owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (scope only; not legal clearance)
- **Approved answer:** Keep `LICENSE` proprietary/all-rights-reserved until
  counsel approves final wording and the contracting entity name; this
  decision does not change the licence. Before paid hosted launch, counsel
  must review: terms of service, acceptable use, privacy notice, DPA,
  subprocessor list and data locations/cross-border access, retention/
  deletion/export and deletion-certificate wording, refund/credit/cancellation/
  grace terms with the MoR, licence/IP/feedback/third-party notices, liability/
  indemnity/warranty/insurance and enterprise order-form terms, tax/invoicing
  responsibility split, security disclosure/safe-harbour wording, residency
  statements (single-region customer data with vendor metadata/backups
  disclosed outside the region) and support/SLA disclaimers. Do not claim
  SOC 2, ISO 27001/27701, HIPAA or PCI DSS certification. PCI payment data
  stays with the billing provider; CronusFlow stores no card data. Public
  trust/security claims must match verified evidence only.
- **Conditions:** Scope and launch-gate record only; legal review is NOT
  complete and no legal clearance or compliance certification is claimed.
  Counsel engagement, review evidence and final documents remain required
  before paid launch and must be recorded in Phase 8 evidence and this log.
  Follow-up owner `schbubba` (interim) until counsel/contracting owner is
  named. Evidence:
  [security, legal and support review](../reports/phase0-security-legal-support-review-2027-01-01.md)
  §3.

### P0-SUPPORT-1 — Hosted support and SLA planning assumptions

- **Accountable owner:** Product/operations owner (interim: `schbubba`)
- **Approvers / delivery partners:** Support lead (to be named), security
  architecture owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (planning assumptions only; no SLA offered)
- **Approved answer:** Keep the current [support model](../support.md) in force:
  best-effort GitHub issues only, internal response targets, no contractual
  SLA, no 24x7 coverage and no monitored email/phone/chat channel; hosted
  cloud support is not currently offered. For a paid hosted pilot, assume
  business-hours, maintainer-led support through a documented channel that
  must be created and published before the first paid customer, existing
  severity definitions, the documented private security-reporting path and
  best-effort escalation outside business hours; make no 24x7 or SLA claim.
  Before paid GA, name a support lead, at least one backup maintainer and an
  on-call/escalation rotation with contacts; publish hosted channel, hours,
  severity/first-response targets, incident/status communication, maintenance
  notice and security-reporting path; implement consented support access and
  dual-approved break-glass; and staff/fund the plan. Triage security reports
  as Critical/High until assessed, escalate immediately and never post
  exploit details or customer personal data in public issues. No contractual
  SLA, uptime guarantee, credit or remedy is approved here; any SLA needs a
  named owner, measured SLOs, funded staffing/cost model, legal review and a
  decision-log entry.
- **Conditions:** Planning assumptions only; self-hosted support is unchanged
  and no hosted support promise is active. Support lead and on-call roles
  remain unstaffed until named in `docs/handover.md` or a later record.
  Update `docs/support.md` with the hosted planning section. Evidence:
  [security, legal and support review](../reports/phase0-security-legal-support-review-2027-01-01.md)
  §4.

### P0-COST-1 — Hosted cost model planning assumptions

- **Accountable owner:** Product/commercial owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead (cost),
  operations/support owner
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (planning assumptions; not prices)
- **Approved answer:** Adopt the
  [hosted cost model](../reports/hosted-cost-model-2027-01-01.md) as the
  Phase 0 cost evidence. Baseline public list-price assumptions: SQL Server
  pooled cloud baseline ~$2,120/month (`db.m6i.xlarge` Multi-AZ, 100 GiB gp3,
  6 Fargate tasks, ALB, KMS, secrets, logs, WAF and 100 GiB S3); SQL Server
  `db.m6i.large` alternative ~$1,759/month pending proof; PostgreSQL pooled
  option ~$853/month planning comparison only while `P0-PG-1` keeps it
  disabled; SQLite dedicated/self-hosted priced separately. Include variable
  scenarios ($5/$25/$75 pooled AI per active account/month at 100 accounts;
  customer-provided keys $0 to CronusFlow), storage/backup rates, and the
  placeholder support reserve ($2,500/month pilot; $10,000–$15,000/month early
  GA). Record that SQL Server is ~84% of the cloud baseline, Multi-AZ cannot
  be stopped and has no readable standby, and unverified rates (for example
  `db.m6i.2xlarge`, KMS requests, Entra post-50k MAU) must be verified before
  selection. Numeric plan prices, trial length, limits, overage rates,
  annual discount and final refund/grace values remain `P0-COM-2`.
- **Conditions:** Planning assumptions only; no price is approved, no revenue
  claim is made and no infrastructure/spend is authorized. Obtain identity/
  billing vendor quotes and measured AI/support data before `P0-COM-2` prices;
  recheck AWS list prices before purchase. #1323 remains blocked. Follow-up:
  update [commercial model](saas-commercial-model.md) §9.3.

### Proof follow-up status (2027-01-01)

**Update 2027-01-02:** repository-side raw-store port, collation audit and
hosted lifecycle jobs are complete in `main` (#1343–#1358); #1359 and #1360
are closed as deferred and their remaining AWS/Azure-gated managed
RDS/PITR and pooled-enablement acceptance moved to
[SaaS roadmap](saas-implementation-roadmap.md) Phase 9. The dated status
entries below preserve the 2027-01-01 baseline; #1323 remains blocked and
pooled routes stay disabled.

- **#1323 managed RDS proof:** blocked externally. No AWS account, budget or
  RDS proof is available; see the
  [managed RDS proof status](../reports/managed-rds-sql-server-proof-status-2027-01-01.md).
  The area stays disabled for pooled use.
- **#1325 local RLS stress proof:** local Organization slice passed; see the
  [SQL Server RLS stress proof](../reports/sql-server-rls-stress-proof-2027-01-01.md).
  It is not managed RDS evidence and does not approve pooled enablement.
- **#1298 local raw-store slice proof:** local SQL Server 2022 proof ran
  45 PASS, 0 FAIL, 1 BLOCKED on a disposable container; see the
  [SQL Server pooled raw-store slice proof](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md).
  RLS, role, context-reset, pooled reuse, backfill/FK, concurrent
  `sp_getapplock` and table-level export/deletion checks passed. The blocked
  item is the `pk_project_subresource_idempotency` key width (906 bytes against
  the 900-byte clustered-index limit; schema warning at 1,152 bytes). The
  recommendation is conditional GO for the local isolation pattern and NO-GO
  for pooled hosted enablement. Conditional item owner: `schbubba` (interim
  platform engineering lead); acceptance test: bounded key design with a
  max-length insert within 900 bytes, then a clean rerun; recheck before the
  Phase 0 go/no-go (target 2027-01-15). Raw-store collation/case rules, the
  full 47-table port, hosted lifecycle jobs and managed RDS proof (#1323)
  remain blockers.
- **#1305 backup/recovery validation:** `P0-RAW-4` approved 2027-01-01; see
  the [backup validation report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md).
  Local self-hosted backup tests passed (27 focused, 63 broader); hosted
  export/deletion jobs and managed RDS PITR/restore drill remain
  gaps/blocked (#1323).
- **#1315 Organization collation audit:** see the
  [collation audit](organization-sqlserver-collation-audit.md). The optional
  SQL Server Organization provider now applies explicit
  `Latin1_General_100_BIN2` column collation and RLS predicate comparisons and
  documents/tests enum, hash, trigger/index and trailing-space rules; local
  SQL Server suite passed 28 tests (includes 6 new collation tests), SQLite
  Organization regression passed 168, and architecture tests passed 16.
  Self-hosted SQLite is unchanged. This closes the Organization module
  collation blocker only; the raw-store collation gap from #1298 remains.

## 3. Suggested order and gate rule

1. **2027-01-06:** Assign the split owner (`P0-RAW-6`).
2. **2027-01-08:** Decide the database default, options and connection
   ownership (`P0-RAW-1`, `P0-RAW-5`). These two decisions must be fixed
   before the hosted database proof starts.
3. **2027-01-13:** Decide project archive scope (`P0-RAW-3`).
4. **2027-01-15:** Decide retention and export scope and backup targets
   (`P0-RAW-2`, `P0-RAW-4`), confirm the additional Phase 0 decisions
   (`P0-LAUNCH-1`, `P0-PILOT-1`, `P0-PG-1`, `P0-COM-1`, `P0-COM-2`,
   `P0-DEL-1`), and rerun the managed proof when the cloud account exists.

**Gate rule:** If a decision is not recorded by its due date, keep that area
disabled in pooled hosted mode and carry the decision into the Phase 0 go/no-go
review. The hosted database proof and pooled route enablement should not wait
on open items in their own area.

**Status note (2027-01-01):** the dated sequence above is the original
sequencing record. The 2027-01-01 batches record `P0-RAW-2`, `P0-RAW-3`,
`P0-RAW-4`, `P0-ID-1`, `P0-BILL-1`, `P0-REG-1`, `P0-ACCT-1`, `P0-COST-1`,
`P0-SEC-1`, `P0-LEGAL-1` and `P0-SUPPORT-1`. `P0-COM-2` remains deferred;
the #1323 managed RDS proof remains blocked, and #1298 records a conditional
key-width blocker that keeps pooled hosted enablement on hold.

## 4. Approval record

Each decision needs one outcome row. Use these fields:

| Field | Required content |
|---|---|
| Outcome | `Approved`, `Rejected` or `Deferred` |
| Decided on | Date |
| Named owner | Person accountable for the outcome |
| Evidence | Link to the decision note, proof report or review record |
| Conditions | Any bounded fix, exception or follow-up date |

| ID | Outcome | Decided on | Named owner | Evidence | Conditions |
|---|---|---|---|---|---|
| `P0-RAW-1` | Approved | 2026-12-31 | `schbubba` (interim security architecture owner) | [Issue #1301](https://github.com/schbubba/CronusFlow/issues/1301) | Hosted mode only; self-hosted keeps current behavior. Account-shared connections require a later approved share-grant rule. Implementation must use `organization_id NOT NULL` and remove the global owner-only model from hosted mode. |
| `P0-RAW-2` | Approved | 2027-01-01 | `schbubba` (interim product owner) | [Issue #1306](https://github.com/schbubba/CronusFlow/issues/1306); [raw-store isolation decision](saas-raw-store-isolation.md) §4 and §6 | Hosted diagnostics 30 days/50,000 rows per org, leases and idempotency 24 hours, sessions/tokens 30 days, pairing codes 7 days, OAuth/MCP unchanged (1 hour/1 day); export excludes secrets/diagnostics/leases/idempotency; deletion removes all; self-hosted cap unchanged; see `P0-RAW-2` above. |
| `P0-RAW-3` | Approved | 2027-01-01 | `schbubba` (interim conductor/project domain owner) | [Issue #1304](https://github.com/schbubba/CronusFlow/issues/1304); [raw-store isolation decision](saas-raw-store-isolation.md) §4 and §6 | 23 included tables (existing 13 plus artifact decisions/ratings/revisions/active versions, 4 QA, batches, batch runs); exclude diagnostics, leases and project idempotency; overwrite deletes included rows and stale leases/idempotency; diagnostics stay live; add old/new archive tests; self-hosted unchanged. |
| `P0-RAW-4` | Approved | 2027-01-01 | `schbubba` (interim operations/infrastructure owner) | [Issue #1305](https://github.com/schbubba/CronusFlow/issues/1305); [backup, recovery, export and deletion validation](../reports/backup-recovery-export-deletion-validation-2027-01-01.md) | Managed SQL Server PITR 7-day pilot window plus daily encrypted snapshots 30 days; PostgreSQL equivalent when selected; SQLite file snapshots self-hosted/dedicated; per-org logical export separate; pilot RPO 15 min / RTO 8 h (targets until measured); separate tenant tier same baseline with per-tenant restore; self-hosted unchanged; provider config and managed restore drill blocked by #1323; backup-deletion reapply follows `P0-DEL-1`. |
| `P0-RAW-5` | Approved | 2026-12-31 | `schbubba` (interim platform engineering lead) | [Issue #1297](https://github.com/schbubba/CronusFlow/issues/1297); [SaaS architecture](saas-architecture.md) §5.3.1 | Pilot and proof only, single region `us-east-1`; no production infrastructure or customer data. Exact RDS build and provider storage/I/O maxima are blocked until the cloud account is available; pin and record them before proof. PostgreSQL needs its own live proof before pooled use; SQLite self-hosted/dedicated stays unchanged. Initial region/residency direction is `P0-REG-1`; cost model is `P0-COST-1`; final prices are `P0-COM-2`; backup retention is `P0-RAW-4` (#1305). |
| `P0-RAW-6` | Approved | 2026-12-31 | `schbubba` (interim split owner) | [Issue #1301](https://github.com/schbubba/CronusFlow/issues/1301) | Platform engineering lead is delivery owner; replace when a separate security lead is named. Split design and implementation need separate approval before hosted cutover. |
| `D-SaaS-RAW-1` | Approved | 2026-12-31 | `schbubba` (interim security architecture owner) | [Issue #1301](https://github.com/schbubba/CronusFlow/issues/1301); [raw-store isolation decision](saas-raw-store-isolation.md) | Hosted mode only; self-hosted SQLite files stay unchanged. No further store split or table move without separate approval. Existing schema baseline/ledger and export/restore prerequisites remain. |
| `P0-LAUNCH-1` | Approved | 2027-01-01 | `schbubba` (interim platform engineering lead) | [Issue #1322](https://github.com/schbubba/CronusFlow/issues/1322); [SaaS implementation roadmap](saas-implementation-roadmap.md) §15.2 | Progressive module gates, fail-closed disabled areas, customer communication and unchanged self-hosted/dedicated paths; see `P0-LAUNCH-1` above. |
| `P0-PILOT-1` | Deferred | 2027-01-01 | `schbubba` (interim product owner) | [Issue #1324](https://github.com/schbubba/CronusFlow/issues/1324); [SaaS implementation roadmap](saas-implementation-roadmap.md) §12 | Not before pooled MVSR: no validated paid design-partner demand, 8–14 PM added cost/fork risk. Revisit only with paid commitment, approved gates/exit plan and budget; see `P0-PILOT-1` above. |
| `P0-PG-1` | Deferred | 2027-01-01 | `schbubba` (interim platform engineering lead) | [Issue #1326](https://github.com/schbubba/CronusFlow/issues/1326); [SQL Server EF module viability report](../reports/sql-server-ef-module-viability-2026-12-31.md) §5 | PostgreSQL unavailable for pooled use until live proof passes forced RLS, transaction-local settings, non-owner role, pooler boundaries, initialization, context reset and lifecycle assumptions; see `P0-PG-1` above. |
| `P0-COM-1` | Approved | 2027-01-01 | `schbubba` (interim product/commercial owner) | [Issue #1327](https://github.com/schbubba/CronusFlow/issues/1327); [SaaS commercial model](saas-commercial-model.md) §9.3 | Catalog, provider-key, feature-gating floor and grace/refund policy; see `P0-COM-1` above. |
| `P0-COM-2` | Deferred | 2027-01-01 | `schbubba` (interim product/commercial owner) | [Issue #1327](https://github.com/schbubba/CronusFlow/issues/1327); [SaaS commercial model](saas-commercial-model.md) §9.3; [hosted cost model](../reports/hosted-cost-model-2027-01-01.md) | Cost-model evidence is linked under `P0-COST-1`; numeric prices, trial length, limits, overage and final refund/grace values remain deferred until the named owner records approved values. Revisit by 2027-01-15 or earlier; see `P0-COM-2` above. |
| `P0-DEL-1` | Approved | 2027-01-01 | `schbubba` (interim data platform/security owner) | [Issue #1328](https://github.com/schbubba/CronusFlow/issues/1328); [SaaS domain model](saas-domain-model.md) §5.5 | 30-day cooling-off/export window, verified deletion certificate, 7-year record retention and backup reapply rule, with Phase 1/6 follow-ups; see `P0-DEL-1` above. |
| `P0-ID-1` | Approved | 2027-01-01 | `schbubba` (interim product/security owner) | [Issue #1300](https://github.com/schbubba/CronusFlow/issues/1300); [Issue #1329](https://github.com/schbubba/CronusFlow/issues/1329); [vendor evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md) | Selection direction only: WorkOS AuthKit preferred, Auth0 fallback, Clerk/Entra not selected; separate workforce OIDC with mandatory MFA for platform operators; MFA for account owners; SAML/SCIM Phase 7; no account/contract/dependency/data processing; vendor follow-up owner `schbubba`; see `P0-ID-1` above. |
| `P0-BILL-1` | Approved | 2027-01-01 | `schbubba` (interim product/commercial owner) | [Issue #1300](https://github.com/schbubba/CronusFlow/issues/1300); [Issue #1329](https://github.com/schbubba/CronusFlow/issues/1329); [vendor evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md) | Selection direction only: Paddle MoR preferred, Stripe Managed Payments + Metronome fallback, standard Stripe Billing not MoR, Lemon Squeezy rejected; provider-hosted checkout/no card data; account-level subscription; final refund/grace terms `P0-LEGAL-1`, prices `P0-COM-2`; obtain quotes/DPA before contract; see `P0-BILL-1` above. |
| `P0-REG-1` | Approved | 2027-01-01 | `schbubba` (interim security architecture owner) | [Issue #1300](https://github.com/schbubba/CronusFlow/issues/1300); [Issue #1329](https://github.com/schbubba/CronusFlow/issues/1329); [vendor evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md) | Customer data plane single-region AWS `us-east-1`; vendor identity/billing metadata, support tooling and vendor backups may be outside region as disclosed in DPA/subprocessor list; no EU/UK/other residency promise at launch; legal wording `P0-LEGAL-1`; future region requires separate decision; see `P0-REG-1` above. |
| `P0-ACCT-1` | Approved | 2027-01-01 | `schbubba` (interim product/security architecture owner) | [Issue #1330](https://github.com/schbubba/CronusFlow/issues/1330); [SaaS domain model](saas-domain-model.md) §3.2 and §9 | Account-level billing for multi-org accounts; separate account roles (owner/admin/billing/member) grant no org data; among customer users, account metadata visible only to account roles (platform roles remain separate); platform-assisted consented transfer with audit/last-owner guard; self-service transfer post-MVSR; break-glass not routine transfer; Phase 1/2/6 follow-ups; see `P0-ACCT-1` above. |
| `P0-SEC-1` | Approved | 2027-01-01 | `schbubba` (interim security architecture owner) | [Issue #1302](https://github.com/schbubba/CronusFlow/issues/1302); [security model](saas-security-model.md) §6–§7; [security/legal/support review](../reports/phase0-security-legal-support-review-2027-01-01.md) | Add threats T17–T22 and pooled no-go criteria; controls remain Proposed/untested; launch gates in §7.3 apply; #1323 remains blocked; see `P0-SEC-1` above. |
| `P0-LEGAL-1` | Approved | 2027-01-01 | `schbubba` (interim product owner) | [Issue #1302](https://github.com/schbubba/CronusFlow/issues/1302); [security/legal/support review](../reports/phase0-security-legal-support-review-2027-01-01.md) §3 | Scope and launch gate only: LICENSE remains proprietary/all-rights-reserved; counsel must review terms/privacy/DPA/subprocessors/refunds/residency/support wording; no legal clearance or compliance certification claimed; counsel engagement pending; see `P0-LEGAL-1` above. |
| `P0-SUPPORT-1` | Approved | 2027-01-01 | `schbubba` (interim product/operations owner) | [Issue #1302](https://github.com/schbubba/CronusFlow/issues/1302); [support model](../support.md); [security/legal/support review](../reports/phase0-security-legal-support-review-2027-01-01.md) §4 | Planning assumptions only: current best-effort GitHub-only support stays; no SLA/24x7; hosted pilot business-hours assumption; GA requires named support lead, backup/on-call, published channel/incident process, consented access/break-glass, funded staffing; no SLA/uptime/credit approved; see `P0-SUPPORT-1` above. |
| `P0-COST-1` | Approved | 2027-01-01 | `schbubba` (interim product/commercial owner) | [Issue #1303](https://github.com/schbubba/CronusFlow/issues/1303); [hosted cost model](../reports/hosted-cost-model-2027-01-01.md) | Planning assumptions only: SQL Server pooled cloud baseline ~$2,120/month, PostgreSQL option ~$853/month (disabled pending proof), AI/support placeholders and break-even formula; no prices/spend committed; vendor quotes and measured usage required before `P0-COM-2`; see `P0-COST-1` above. |
