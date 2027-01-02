# Phase 1 and Phase 2 SaaS issue map

Status: **issue map created 2027-01-01; updated 2027-01-02.** The owner
approved and created the Phase 1 and Phase 2 backlog issues listed here. This
map links planned IDs to issue numbers; it does not enable hosted traffic,
billing or pooled routes and does not claim a managed RDS proof or live
identity-provider acceptance.

Status (2027-01-02): Phase 1 issues and tracker #1380 are closed. `P1RAW-17`
(#1359) and `P1RAW-18` (#1360) were closed as deferred, not complete; their
remaining AWS/Azure-gated acceptance moved to
[SaaS implementation roadmap](saas-implementation-roadmap.md) Phase 9. In
Phase 2, all `P2ID-01`–`P2ID-12` (#1368–#1379) and tracker #1381 are closed
after host route composition and minimal auth/support UI wiring were added;
the evidence and remaining deployment limits are in the
[Phase 2 acceptance report](../reports/saas-phase2-acceptance-evidence-2027-01-02.md).
No Phase 2 issue was blocked on AWS or Azure.

Related records:
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[Phase 1 raw-store SQL Server port plan](saas-phase1-raw-store-sqlserver-port-plan.md),
[SaaS domain model](saas-domain-model.md),
[SaaS security model](saas-security-model.md),
[SaaS Phase 0 decision log](saas-phase0-decision-log.md),
[SaaS raw-store isolation decision](saas-raw-store-isolation.md),
[external-dependency backlog](../backlog/README.md) and
[documentation index](../README.md).

## 1. Phase trackers

| Planned ID | Issue | Title |
|---|---|---|
| `PHASE1` | [#1380](https://github.com/schbubba/CronusFlow/issues/1380) | Phase 1: Control plane and tenant domain tracker |
| `PHASE2` | [#1381](https://github.com/schbubba/CronusFlow/issues/1381) | Phase 2: Hosted identity, authorization and tenant resolution tracker |

## 2. Raw-store SQL Server port issues (`P1RAW`)

These issues come from the
[Phase 1 raw-store SQL Server port plan](saas-phase1-raw-store-sqlserver-port-plan.md).
Audits, key-width design, provider foundation and lifecycle contracts start in
Phase 1; the complete 47-table data-plane port and hosted lifecycle hooks land
in Phase 3.

| Planned ID | Issue | Title | Depends on |
|---|---|---|---|
| `P1RAW-01` | [#1343](https://github.com/schbubba/CronusFlow/issues/1343) | Raw-store SQL Server: fix project_subresource_idempotency key width and audit all raw keys | None; Phase 0 #1298 conditional item |
| `P1RAW-02` | [#1344](https://github.com/schbubba/CronusFlow/issues/1344) | Raw-store SQL Server: audit and apply collation and case rules | Audit now; implementation after #1345 |
| `P1RAW-03` | [#1345](https://github.com/schbubba/CronusFlow/issues/1345) | Raw-store SQL Server: build provider foundation, schema validator, roles and live CI job | #1343; coordinate #1374 |
| `P1RAW-04` | [#1346](https://github.com/schbubba/CronusFlow/issues/1346) | Raw-store SQL Server: replace SQLite-specific store SQL constructs | #1345 |
| `P1RAW-05` | [#1347](https://github.com/schbubba/CronusFlow/issues/1347) | Raw-store SQL Server: port platform identity tables (9 tables) | #1345, #1346, #1344 |
| `P1RAW-06` | [#1348](https://github.com/schbubba/CronusFlow/issues/1348) | Raw-store SQL Server: port organization security tables (9 tenant tables) | #1345, #1346, #1344 |
| `P1RAW-07` | [#1349](https://github.com/schbubba/CronusFlow/issues/1349) | Raw-store SQL Server: port connection tables (3 tenant tables) | #1345, #1346, #1344 |
| `P1RAW-08` | [#1350](https://github.com/schbubba/CronusFlow/issues/1350) | Raw-store SQL Server: port project and dated-record tables (5 tenant tables) | #1343, #1345, #1346, #1344 |
| `P1RAW-09` | [#1351](https://github.com/schbubba/CronusFlow/issues/1351) | Raw-store SQL Server: port run, approval and run-artifact tables (8 tenant tables) | #1345, #1346, #1344 |
| `P1RAW-10` | [#1352](https://github.com/schbubba/CronusFlow/issues/1352) | Raw-store SQL Server: port artifact review, revision and diagnostic tables (7 tenant tables) | #1345, #1346, #1344; unscoped-diagnostics decision |
| `P1RAW-11` | [#1353](https://github.com/schbubba/CronusFlow/issues/1353) | Raw-store SQL Server: port QA and batch tables (6 tenant tables) | #1345, #1346, #1344 |
| `P1RAW-12` | [#1354](https://github.com/schbubba/CronusFlow/issues/1354) | Raw-store SQL Server: enforce explicit tenant scope and gate hosted routes | #1345; slices #1347–#1353 |
| `P1RAW-13` | [#1355](https://github.com/schbubba/CronusFlow/issues/1355) | Hosted lifecycle: implement raw-store organization export (.sfexport v1) | #1347–#1354; #1366 (export and object-storage contracts) |
| `P1RAW-14` | [#1356](https://github.com/schbubba/CronusFlow/issues/1356) | Hosted lifecycle: implement raw-store DeletionJob and module purge hooks | #1347–#1354; #1366 |
| `P1RAW-15` | [#1357](https://github.com/schbubba/CronusFlow/issues/1357) | Hosted lifecycle: implement raw-store retention jobs (P0-RAW-2) | #1347–#1354; #1364, #1366 (retention and object-storage contracts) |
| `P1RAW-16` | [#1358](https://github.com/schbubba/CronusFlow/issues/1358) | Hosted lifecycle: align hosted ProjectBackup and overwrite cleanup (P0-RAW-3) | #1350–#1354; #1366 (object-storage contract) |
| `P1RAW-17` | [#1359](https://github.com/schbubba/CronusFlow/issues/1359) | Hosted lifecycle: prove managed SQL Server backup/PITR restore and deletion reapply | Closed 2027-01-02 as deferred; remaining acceptance moved to [roadmap Phase 9](saas-implementation-roadmap.md) and [external-dependency backlog](../backlog/README.md) |
| `P1RAW-18` | [#1360](https://github.com/schbubba/CronusFlow/issues/1360) | Phase 1 raw-store port tracker and pooled enablement gate | Closed 2027-01-02 as deferred; managed proof and pooled-enablement acceptance moved to [roadmap Phase 9](saas-implementation-roadmap.md) |

## 3. Phase 1 control plane and tenant domain issues (`P1CP`)

| Planned ID | Issue | Title | Depends on |
|---|---|---|---|
| `P1CP-01` | [#1361](https://github.com/schbubba/CronusFlow/issues/1361) | Phase 1 Platform: create control-plane foundation and schema | None |
| `P1CP-02` | [#1362](https://github.com/schbubba/CronusFlow/issues/1362) | Phase 1 Platform: implement account, membership, organization-link and platform-role domain | #1361 |
| `P1CP-03` | [#1363](https://github.com/schbubba/CronusFlow/issues/1363) | Phase 1 Platform: add operator bootstrap, platform-role separation and platform API/CLI | #1361, #1362 |
| `P1CP-04` | [#1364](https://github.com/schbubba/CronusFlow/issues/1364) | Phase 1 Platform: build durable hosted job runner and idempotent provisioning contracts | #1361, #1362 |
| `P1CP-05` | [#1365](https://github.com/schbubba/CronusFlow/issues/1365) | Phase 1 Platform: implement tenant lifecycle state machine, events and audit | #1361, #1362, #1364 |
| `P1CP-06` | [#1366](https://github.com/schbubba/CronusFlow/issues/1366) | Phase 1 Platform: add support-access grants, export/deletion job and object-storage contracts, and module purge hooks | #1361, #1362, #1364 |
| `P1CP-07` | [#1367](https://github.com/schbubba/CronusFlow/issues/1367) | Phase 1 Platform: verify control-plane boundaries and self-hosted regression | #1361–#1366 |

`P1CP-02` (#1362) delivers the `P0-ACCT-1` ownership-transfer operator runbook.
`P1CP-06` (#1366) owns the object-storage contract consumed by `P1RAW-13` to
`P1RAW-16`; the full hosted adapter remains data-plane/infrastructure work.

## 4. Phase 2 hosted identity, authorization and tenant resolution issues (`P2ID`)

Status (2027-01-02): `P2ID-01`–`P2ID-12` (#1368–#1379) and tracker #1381
are closed. `P2ID-11` (#1378) and `P2ID-12` (#1379) deliver the audit,
rate-limit, IdP-outage and acceptance evidence; `P2ID-03`–`P2ID-10`
(#1370–#1377) add the Network-mode host routes and minimal auth/support UI
wiring in the
[Phase 2 acceptance report](../reports/saas-phase2-acceptance-evidence-2027-01-02.md).
Their foundation service layer and UI skeletons are recorded in the
[identity evidence report](../reports/saas-phase2-identity-evidence-2027-01-01.md).
The guardrails below remain in force and hosted traffic is still disabled.

| Planned ID | Issue | Title | Depends on |
|---|---|---|---|
| `P2ID-01` | [#1368](https://github.com/schbubba/CronusFlow/issues/1368) | Phase 2 identity: build hosted OIDC client foundation with separate customer and operator trust paths | #1362 |
| `P2ID-02` | [#1369](https://github.com/schbubba/CronusFlow/issues/1369) | Phase 2 identity: add hosted shared session store, rotation, logout and revocation | #1361, #1368 |
| `P2ID-03` | [#1370](https://github.com/schbubba/CronusFlow/issues/1370) | Phase 2 identity: add customer OIDC sign-in/out, hosted login/consent/logout UI and additive auth/me | #1368, #1369 |
| `P2ID-04` | [#1371](https://github.com/schbubba/CronusFlow/issues/1371) | Phase 2 identity: add platform operator OIDC sign-in with separate workforce IdP and mandatory MFA | #1368, #1369, #1363 |
| `P2ID-05` | [#1372](https://github.com/schbubba/CronusFlow/issues/1372) | Phase 2 identity: enforce MFA policy for privileged customer roles and platform operators | #1368, #1370, #1371 |
| `P2ID-06` | [#1373](https://github.com/schbubba/CronusFlow/issues/1373) | Phase 2 identity: provision account membership and invitations from IdP claims | #1362, #1364, #1370 |
| `P2ID-07` | [#1374](https://github.com/schbubba/CronusFlow/issues/1374) | Phase 2 identity: implement tenant resolution service and immutable TenantContext | #1365, #1369, #1373 |
| `P2ID-08` | [#1375](https://github.com/schbubba/CronusFlow/issues/1375) | Phase 2 identity: enforce platform-role route authorization and hosted authorization matrix | #1363, #1373, #1374 |
| `P2ID-09` | [#1376](https://github.com/schbubba/CronusFlow/issues/1376) | Phase 2 identity: preserve hosted service identities and API tokens with revocation | #1374, #1375 |
| `P2ID-10` | [#1377](https://github.com/schbubba/CronusFlow/issues/1377) | Phase 2 identity: add support-access session issuance, revocation and consent page skeleton | #1366, #1371, #1374, #1375 |
| `P2ID-11` | [#1378](https://github.com/schbubba/CronusFlow/issues/1378) | Phase 2 identity: add hosted auth audit, rate limits, lockout and IdP outage handling | #1370, #1371, #1373, #1375, #1377 |
| `P2ID-12` | [#1379](https://github.com/schbubba/CronusFlow/issues/1379) | Phase 2 identity: verify hosted identity and authorization boundaries and self-hosted regression | #1368–#1378 |

## 5. Guardrails and status

- Phase 1 issues and tracker #1380 are closed. Phase 2 issues and tracker
  #1381 are closed after host/UI integration; no Phase 2 issue had an
  AWS/Azure-blocking acceptance criterion.
- Self-hosted SQLite and local authentication stay unchanged. No pooled hosted
  route, customer billing or hosted traffic is enabled by these issues.
- Hosted routes compose only when `CronusFlow:HostedIdentity:Enabled` is true
  and the host runs in Network mode. Pending OIDC transactions, invitations,
  hosted credentials and support sessions use process-local stores; hosted
  sessions use SQLite. Multi-host deployment needs shared adapters or sticky
  routing before replicas are enabled. Credential management routes require
  hosted organization-role projection and stay default-deny until those
  assignments exist in the organization role store.
- Enterprise SAML/SCIM stays deferred to Phase 7.
- The managed RDS/PITR proof and pooled Phase 0/Phase 1 enablement acceptance
  moved to [roadmap Phase 9](saas-implementation-roadmap.md); #1359 and #1360
  are closed as deferred, not complete. The gate stays blocked and disabled
  until Phase 9 passes; see the
  [external-dependency backlog](../backlog/README.md).
- Live identity-provider setup and acceptance remains external evidence and is
  not claimed.
