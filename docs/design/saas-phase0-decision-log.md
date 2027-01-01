# SaaS Phase 0 decision log

> **Status:** Decision log, updated 2027-01-01.
> `P0-RAW-1`, `P0-RAW-5`, `P0-RAW-6`, `D-SaaS-RAW-1` and the additional Phase 0
> outcomes in §2 are approved or deferred as shown in §4. Other answers remain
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
[SQL Server RLS stress proof](../reports/sql-server-rls-stress-proof-2027-01-01.md)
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
- **Status:** Proposed
- **Recommended answer:** In hosted mode, delete diagnostics after 30 days and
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

### P0-RAW-3 — Project archive exclusions

- **Accountable owner:** Conductor/project domain owner
- **Approvers / delivery partners:** Backup and restore owner (delivery)
- **Due date:** 2027-01-13
- **Status:** Proposed
- **Recommended answer:** In hosted mode, include `artifact_decisions`,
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

### P0-RAW-4 — Backup and recovery level

- **Accountable owner:** Operations/infrastructure owner
- **Approvers / delivery partners:** Product owner (approves service targets)
- **Due date:** 2027-01-15
- **Status:** Proposed
- **Recommended answer:** Use managed SQL Server point-in-time recovery
  (restore to a chosen moment) with a 7-day window at pilot, plus daily
  encrypted snapshots kept for 30 days. PostgreSQL uses equivalent provider
  backup/PITR when selected as the option; SQLite uses file snapshots and is
  not the pooled default. Keep per-organization logical export as a separate
  restore option; it does not replace provider backup. Pilot target: recovery
  point 15 minutes and recovery time 8 hours. Review tighter targets before
  paid GA. The separate tenant tier uses the same baseline with per-tenant
  restore. Self-hosted backup stays unchanged.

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
  final backup retention remains `P0-RAW-4`. This removes `P0-RAW-5` as a
  decision blocker for proof issues #1298 and #1299. Managed RDS validation
  needs an approved cloud account and budget; the exact RDS build and
  provider storage/I/O maxima are blocked until that account is available and
  must be pinned in the proof report.
- **Conditions:** Pilot and proof only; no production infrastructure or
  customer data. Single-region pilot; final production region and
  data-residency commitments remain with the identity, billing and
  data-residency decision (#1300). Pricing and unit economics remain with
  #1303. Backup retention beyond the 7-day PITR pilot window remains
  `P0-RAW-4` (#1305). A change to provider, region, edition, tier, collation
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
  §11 track as an optional later offer only if a design partner commits to a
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
  existing `StoryForgePostgreSqlSchemaRunner.cs` initializes modules through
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
  final refund/credit terms remain subject to #1302 legal review.

### P0-COM-2 — Initial prices, trial length, limits and overage rates

- **Accountable owner:** Product/commercial owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead (cost),
  operations owner
- **Due date:** 2027-01-15
- **Status:** Deferred on 2027-01-01
- **Deferred answer:** The initial plan names and prices, trial length,
  included limits, overage rates, annual discount, final refund/credit terms
  and final grace-period values are deferred until #1303 records the hosted
  cost model and unit economics. Gate: #1303 evidence is linked in this log
  and the named owner records approved values with a date. Revisit date: by
  2027-01-15, or earlier when #1303 cost evidence is approved; if #1303 is
  still open on 2027-01-15, stay deferred and record a new revisit date. No
  published price list, trial duration or overage billing before that
  approval. The interim policy in `P0-COM-1` applies; cost-model assumptions
  remain planning assumptions and are not a pricing commitment.

### P0-DEL-1 — Customer deletion cooling-off and evidence policy

- **Accountable owner:** Data platform/security owner (interim: `schbubba`)
- **Approvers / delivery partners:** Product owner, legal/privacy owner (#1302)
- **Due date:** 2027-01-15
- **Status:** Approved on 2027-01-01 (interim policy until #1302 legal review)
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
  certificate; retain it for 7 years unless #1302 sets another legal period.
  Retain only minimal billing/financial records required by provider terms and
  law (target 7 years where tax/accounting applies), never customer business
  content. Encrypted provider backups/PITR copies (proposed 7-day PITR and
  30-day daily snapshots under `P0-RAW-4`/#1305) may keep deleted data until
  expiry; restoring a backup must reapply the deletion list or idempotent
  purge before customer access. Diagnostic/operational retention and export
  scope remain #1306; backup/restore validation and lifecycle tests remain
  #1305; legal review #1302 must confirm terms before paid launch.
- **Phase 1 follow-up:** add `DeletionJob` state, module purge contracts,
  deletion certificate/platform metadata storage, verification checks and
  backup-deletion reconciliation to `StoryForge.Platform` work.
- **Phase 6 follow-up:** add customer self-service and support-assisted export,
  deletion request/cancel during cooling-off, status display and authorized
  certificate access in the hosted UI/API.

### Proof follow-up status (2027-01-01)

- **#1323 managed RDS proof:** blocked externally. No AWS account, budget or
  RDS proof is available; see the
  [managed RDS proof status](../reports/managed-rds-sql-server-proof-status-2027-01-01.md).
  The area stays disabled for pooled use.
- **#1325 local RLS stress proof:** local Organization slice passed; see the
  [SQL Server RLS stress proof](../reports/sql-server-rls-stress-proof-2027-01-01.md).
  It is not managed RDS evidence and does not approve pooled enablement.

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
| `P0-RAW-1` | Approved | 2026-12-31 | `schbubba` (interim security architecture owner) | [Issue #1301](https://github.com/schbubba/StoryForge/issues/1301) | Hosted mode only; self-hosted keeps current behavior. Account-shared connections require a later approved share-grant rule. Implementation must use `organization_id NOT NULL` and remove the global owner-only model from hosted mode. |
| `P0-RAW-2` | Not recorded | — | — | — | — |
| `P0-RAW-3` | Not recorded | — | — | — | — |
| `P0-RAW-4` | Not recorded | — | — | — | — |
| `P0-RAW-5` | Approved | 2026-12-31 | `schbubba` (interim platform engineering lead) | [Issue #1297](https://github.com/schbubba/StoryForge/issues/1297); [SaaS architecture](saas-architecture.md) §5.3.1 | Pilot and proof only, single region `us-east-1`; no production infrastructure or customer data. Exact RDS build and provider storage/I/O maxima are blocked until the cloud account is available; pin and record them before proof. PostgreSQL needs its own live proof before pooled use; SQLite self-hosted/dedicated stays unchanged. Final region/residency is #1300; cost model is #1303; backup retention is #1305. |
| `P0-RAW-6` | Approved | 2026-12-31 | `schbubba` (interim split owner) | [Issue #1301](https://github.com/schbubba/StoryForge/issues/1301) | Platform engineering lead is delivery owner; replace when a separate security lead is named. Split design and implementation need separate approval before hosted cutover. |
| `D-SaaS-RAW-1` | Approved | 2026-12-31 | `schbubba` (interim security architecture owner) | [Issue #1301](https://github.com/schbubba/StoryForge/issues/1301); [raw-store isolation decision](saas-raw-store-isolation.md) | Hosted mode only; self-hosted SQLite files stay unchanged. No further store split or table move without separate approval. Existing schema baseline/ledger and export/restore prerequisites remain. |
| `P0-LAUNCH-1` | Approved | 2027-01-01 | `schbubba` (interim platform engineering lead) | [Issue #1322](https://github.com/schbubba/StoryForge/issues/1322); [SaaS implementation roadmap](saas-implementation-roadmap.md) §14.2 | Progressive module gates, fail-closed disabled areas, customer communication and unchanged self-hosted/dedicated paths; see `P0-LAUNCH-1` above. |
| `P0-PILOT-1` | Deferred | 2027-01-01 | `schbubba` (interim product owner) | [Issue #1324](https://github.com/schbubba/StoryForge/issues/1324); [SaaS implementation roadmap](saas-implementation-roadmap.md) §11 | Not before pooled MVSR: no validated paid design-partner demand, 8–14 PM added cost/fork risk. Revisit only with paid commitment, approved gates/exit plan and budget; see `P0-PILOT-1` above. |
| `P0-PG-1` | Deferred | 2027-01-01 | `schbubba` (interim platform engineering lead) | [Issue #1326](https://github.com/schbubba/StoryForge/issues/1326); [SQL Server EF module viability report](../reports/sql-server-ef-module-viability-2026-12-31.md) §5 | PostgreSQL unavailable for pooled use until live proof passes forced RLS, transaction-local settings, non-owner role, pooler boundaries, initialization, context reset and lifecycle assumptions; see `P0-PG-1` above. |
| `P0-COM-1` | Approved | 2027-01-01 | `schbubba` (interim product/commercial owner) | [Issue #1327](https://github.com/schbubba/StoryForge/issues/1327); [SaaS commercial model](saas-commercial-model.md) §9.3 | Catalog, provider-key, feature-gating floor and grace/refund policy; see `P0-COM-1` above. |
| `P0-COM-2` | Deferred | 2027-01-01 | `schbubba` (interim product/commercial owner) | [Issue #1327](https://github.com/schbubba/StoryForge/issues/1327); [SaaS commercial model](saas-commercial-model.md) §9.3 | Numeric prices, trial length, limits, overage and final refund/grace values deferred until #1303 cost model is linked and approved. Revisit by 2027-01-15 or when #1303 cost evidence is approved; see `P0-COM-2` above. |
| `P0-DEL-1` | Approved | 2027-01-01 | `schbubba` (interim data platform/security owner) | [Issue #1328](https://github.com/schbubba/StoryForge/issues/1328); [SaaS domain model](saas-domain-model.md) §5.5 | 30-day cooling-off/export window, verified deletion certificate, 7-year record retention and backup reapply rule, with Phase 1/6 follow-ups; see `P0-DEL-1` above. |
