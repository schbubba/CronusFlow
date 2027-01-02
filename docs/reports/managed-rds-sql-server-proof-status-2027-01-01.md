# Managed RDS SQL Server proof status

- **Issues:** [#1323](https://github.com/schbubba/StoryForge/issues/1323) (closed; tracked in the [external-dependency backlog](../backlog/README.md)); Phase 1 issues #1359 (`P1RAW-17`) and #1360 (`P1RAW-18`) closed 2027-01-02 as deferred to roadmap Phase 9
- **Date:** 2027-01-01
- **Type:** Blocked Phase 0 proof status record
- **Scope:** Approved `P0-RAW-5` managed target in
  [SaaS architecture](../design/saas-architecture.md) §5.3.1

## 1. Status

**BLOCKED EXTERNALLY — no managed RDS proof was run.**

**Update 2027-01-02:** the remaining AWS/Azure-gated acceptance from Phase 1
issues #1359 (`P1RAW-17`) and #1360 (`P1RAW-18`) moved to the
[SaaS implementation roadmap](../design/saas-implementation-roadmap.md) Phase
9; both issues are closed as deferred, not complete. The gate remains blocked
and disabled.

No approved AWS cloud account, budget and credentials were available for this
work. No RDS instance was provisioned, no RDS connection was made, and no
production infrastructure or customer data exists from this record.

The following items remain unpinned or unconfirmed:

- the current Amazon RDS for Microsoft SQL Server 2022 Standard Edition
  major version 16.0 engine build in `us-east-1`;
- the exact instance class, storage and I/O maxima, autoscaling limits and
  Multi-AZ configuration for the approved pilot target;
- RDS feature support for RLS, `SESSION_CONTEXT` and `sp_getapplock` on the
  pinned build;
- all §6 live test results in the
  [SQL Server EF module viability report](sql-server-ef-module-viability-2026-12-31.md);
- RDS lock waits, deadlocks, pool behavior and TLS-required results.

The local Organization stress proof (#1325,
[report](sql-server-rls-stress-proof-2027-01-01.md)) and the local viability
proof (#1299) are local container evidence only. They do **not** replace this
managed proof.

## 2. Approved target not yet provisioned

The approved target and conditions are in
[SaaS architecture](../design/saas-architecture.md) §5.3.1 and
[Phase 0 decision log](../design/saas-phase0-decision-log.md) `P0-RAW-5`:

| Item | Approved target | Status |
|---|---|---|
| Provider and region | Amazon Web Services, `us-east-1`, single region for pilot | Not provisioned |
| Database | Amazon RDS for SQL Server 2022 Standard Edition, major version 16.0, compatibility level 160, Multi-AZ DB instance | Build and limits not pinned |
| Sizing | `db.m6i.xlarge` (4 vCPU, 16 GiB), 100 GiB encrypted storage, 1 TiB autoscaling cap | Provider limits not confirmed |
| Databases | Separate platform identity and tenant data databases with separate owner and application logins | Not created |
| Network and transport | Private VPC subnets, no public access, TLS required | Not configured |
| Backups | 7-day pilot PITR; final retention is approved under `P0-RAW-4` (#1305) | Not configured |
| Pool ceiling | 40 API/control plane, 20 worker, 8 reporting/export, 2 migration/owner | Not exercised on RDS |

## 3. External blocker, owner and next steps

- **External blocker:** approved AWS cloud account and budget are not recorded
  and no cloud account is available for this proof.
- **Named owner:** `schbubba` (interim platform engineering lead) owns the
  next step. The operations owner is the delivery partner for the cloud
  account, budget and managed limits.
- **Next steps:**
  1. Record the approved AWS account and budget, or keep the area disabled.
  2. Read the current RDS-supported SQL Server 2022 Standard 16.0 build in
     `us-east-1`; pin and record the exact build, instance class, storage and
     I/O limits, autoscaling, Multi-AZ settings and PITR options. Stop and
     update `P0-RAW-5` if an approved choice is unsupported.
  3. Confirm RDS supports RLS, `SESSION_CONTEXT` and `sp_getapplock` on the
     pinned build.
  4. Provision the pilot target only after approval. Create separate
     owner/migration and application logins; confirm no application login is
     table owner, `db_owner` or `sysadmin`, and no login has
     `ALTER ANY SECURITY POLICY`.
  5. Repeat the §6 live plan from the viability report on RDS with TLS
     required, including all triggers, CHECK constraints, filtered indexes,
     covered RLS tables, missing/invalid context, cross-tenant writes, context
     reset paths, concurrent tenants, pool ceilings, concurrent initialization
     with `sp_getapplock`, lock waits and deadlocks.
  6. Complete the raw-store, export, deletion and backup/PITR checks when
     #1298, #1305 and #1306 permit.
  7. Write the managed proof results to the proof report and update the Phase 0
     decision log and the Phase 0 go/no-go record (#1307 is closed and tracked
     in the [external-dependency backlog](../backlog/README.md)).
  8. Destroy temporary proof resources unless a separate approved pilot
     decision keeps them. Do not store customer data.

**Gate:** No hosted route or pooled enablement is allowed while this proof is
blocked. This item is tracked in the
[external-dependency backlog](../backlog/README.md); its remaining acceptance
is in [roadmap Phase 9](../design/saas-implementation-roadmap.md) and issue
#1323 plus Phase 1 issues #1359 and #1360 are closed. The proof remains
blocked and disabled until the external inputs are available. This record is
not a proof pass.

## 4. Acceptance status for #1323

**Status note:** Issue #1323 is closed as a deferred external dependency, not
completed work. The unchecked items remain the acceptance criteria.

- [x] External blocker is named with an owner and next steps.
- [ ] AWS account and budget approval is recorded (blocked).
- [ ] Exact RDS build, instance class, storage/I/O limits and Multi-AZ settings
      are pinned (blocked).
- [ ] RDS feature support for RLS, `SESSION_CONTEXT` and `sp_getapplock` is
      confirmed (blocked).
- [ ] The §6 live test plan passes on RDS with TLS required (not run).
- [ ] Lock waits, deadlocks and pool behavior are recorded against the pilot
      thresholds on RDS (not run).
- [x] No production infrastructure or customer data is left behind.

## 5. References

- [Phase 0 decision log](../design/saas-phase0-decision-log.md) `P0-RAW-5`
- [SaaS architecture](../design/saas-architecture.md) §5.3.1
- [SQL Server EF module viability report](sql-server-ef-module-viability-2026-12-31.md) §5–§6
- [SQL Server RLS stress proof](sql-server-rls-stress-proof-2027-01-01.md) (#1325)
- [SaaS raw-store isolation decision](../design/saas-raw-store-isolation.md) §5–§7
