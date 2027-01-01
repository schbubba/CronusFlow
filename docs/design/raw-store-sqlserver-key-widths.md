# Raw-store SQL Server key widths and the 47-table catalogue

Issue #1343 makes every raw-store key fit the SQL Server 2022 limits before the
hosted raw-store slices proceed. This catalogue covers all 47 raw-store tables
from the inventory in [raw-store isolation](saas-raw-store-isolation.md) §8.
The baseline created by the new provider covers the 41 tables of #1347 through
#1352; the six QA/batch tables stay on SQLite until #1353 and list their planned
hosted keys here.

## Policy

- Every identifier, key, token, hash, status and enum has an explicit bounded
  `nvarchar(...)` with `COLLATE Latin1_General_100_BIN2`. No key relies on the
  database default collation. Organization keys stay `nvarchar(128)`; columns
  whose domain validation allows 200 characters use `nvarchar(200)` so valid
  API input is not rejected: project IDs, milestone/target IDs, artifact and
  family IDs, edge artifact IDs, workflow IDs/versions, output names, actor
  user IDs, route keys, resource IDs and idempotency keys.
- Timestamps use `nvarchar(33)` BIN2 and dates in key positions use bounded
  `nvarchar(33)` / ISO text so lexical and chronological order agree.
- SQL Server clustered keys are at most **900 bytes**; nonclustered unique
  keys and indexes are at most **1700 bytes**. The provider validator sums
  `sys.columns.max_length` for every key column and fails closed above the
  limit or on `nvarchar(max)` in a key.
- Wide original composite keys get a `bigint IDENTITY(1,1)` surrogate primary
  key where needed, with the full natural uniqueness kept in a bounded unique
  index:
  - `project_subresource_idempotency.idempotency_row_id` (8 bytes)
  - `project_uploads.upload_row_id` (8 bytes)
  - `project_artifacts.artifact_row_id` (8 bytes)
  - `project_artifact_edges.edge_row_id` (8 bytes)
  - `artifact_decisions.decision_row_id` (8 bytes)
  - `artifact_ratings.rating_id` (8 bytes)
  - `artifact_active_versions.active_version_row_id` (8 bytes)
- All 32 tenant tables have a direct, non-null `organization_id nvarchar(128)
  BIN2` and at least one organization-leading index.

## Project subresource idempotency (#1343)

The self-hosted SQLite natural key has no bounded width: the current
`project_subresource_idempotency_scope` index can reach 906 bytes of UTF-8 text.
The hosted SQL Server design replaces that index with:

| Column | Type | Bytes |
|---|---|---:|
| `organization_id` | `nvarchar(128) BIN2` | 256 |
| `key_version` | `int` | 4 |
| `key_hash` | `binary(32)` | 32 |
| **Unique index `UX_project_subresource_idempotency_key`** | | **292** |

`key_version` starts at 1. `key_hash` is SHA-256 of a length-prefixed canonical
encoding of the complete natural key: `organization_id`, `project_id`,
`actor_user_id`, `route_key`, `idempotency_key`. The natural key columns remain
on the row and keep the domain limits (128 characters for `organization_id`;
200 characters for `project_id`, `actor_user_id`, `route_key` and
`idempotency_key`; `resource_id` is also 200). A hash match always reads and
compares the complete natural key; a mismatch or collision throws
`RawStoreIdempotencyCollisionException` and fails closed. The hosted
`RawStoreIdempotencyRepository` uses this check on replay, not only as a
standalone helper. The provider's live
tests insert a 200-character key and its 292-byte hash index, reject a duplicate
with SQL Server 2601/2627, reject a 201-character key, and verify the
fail-closed collision check.

The #1298 slice 0 key-width blocker is therefore unblocked for this table: the
new provider runs the key-width slice against SQL Server 2022 with 0 blocked
keys. This is not a rerun of the full #1298 pooled proof and makes no managed
RDS or RLS claim.

## Key catalogue (47 tables)

All widths are calculated SQL Server key bytes. `UQ` means a unique constraint
or unique index; `IX` means a non-unique index; `PK` is the clustered primary
key unless marked otherwise. Platform tables live in the platform identity
database; tenant tables live in the tenant data database.

| # | Table | Store / group | Primary key and main unique keys | Organization key | Max key width (limit) |
|---:|---|---|---|---|---:|
| 1 | `users` | Platform #1347 | PK `user_id` 256 | Platform scope | 256 (900) |
| 2 | `user_logins` | Platform #1347 | PK `user_id` 256; UQ `login_name` 512 (`CI_AS_SC`) | Platform scope | 512 (1700) |
| 3 | `owners` | Platform #1347 | PK `id` 4, CHECK `id = 1` | Platform scope | 4 (900) |
| 4 | `user_preferences` | Platform #1347 | PK `user_id` 256 | Platform scope | 256 (900) |
| 5 | `sessions` | Platform #1347 | PK `id_hash` 256 | Optional platform/user reference | 256 (900) |
| 6 | `api_tokens` | Platform #1347 | PK `token_id` 256; UQ `hash` 512 | Optional platform/user reference | 512 (1700) |
| 7 | `pairing_codes` | Platform #1347 | PK `code_hash` 256 | Optional platform/user reference | 256 (900) |
| 8 | `user_active_organizations` | Platform #1347 | PK `user_id` 256 | Platform scope | 256 (900) |
| 9 | `organizations` | Platform #1347 | PK `organization_id` 256; IX parent 256 | Platform scope | 256 (900) |
| 10 | `role_assignments` | Tenant #1348 | PK `assignment_id` 256; UQ active `(org, scope_type, scope_id, principal_type, principal_id, role_id)` 960 | Direct, non-null | 960 (1700) |
| 11 | `service_identities` | Tenant #1348 | PK `service_identity_id` 256; UQ `(org, service_identity_id)` 512 | Direct, non-null | 512 (1700) |
| 12 | `service_identity_tokens` | Tenant #1348 | PK `token_id` 256; UQ `(org, hash)` 768 | Direct, non-null | 768 (1700) |
| 13 | `organization_invitations` | Tenant #1348 | PK `invitation_id` 256; UQ pending `(org, invited_user_id)` 512 | Direct, non-null | 576 (1700) |
| 14 | `organization_agents` | Tenant #1348 | PK `agent_id` 256; UQ `(org, agent_id)` 512; UQ `(org, service_identity_id)` 512 | Direct, non-null | 512 (1700) |
| 15 | `organization_agent_revisions` | Tenant #1348 | PK `(org, agent_id, revision)` 516 | Direct, non-null | 516 (900) |
| 16 | `oauth_authorization_codes` | Tenant #1348 | PK `code_hash` 256; IX `(org, expires_at)` 322 | Direct, non-null | 322 (1700) |
| 17 | `oauth_mcp_tokens` | Tenant #1348 | PK `token_id` 256; UQ `(org, token_hash)` 512 | Direct, non-null | 512 (1700) |
| 18 | `mcp_delegations` | Tenant #1348 | PK `delegation_id` 256; UQ `(org, delegation_hash)` 512 | Direct, non-null | 512 (1700) |
| 19 | `service_connections` | Tenant #1349 | PK `connection_id` 256; UQ `(org, secret_ref)` 768; UQ `(org, connection_id)` 512 | Direct, non-null | 768 (1700) |
| 20 | `project_connection_grants` | Tenant #1349 | PK `grant_id` 256; UQ active `(org, project_id, connection_id)` 912 | Direct, non-null | 912 (1700) |
| 21 | `project_connection_defaults` | Tenant #1349 | PK `(org, project_id, service_kind)` 784 | Direct, non-null | 784 (900) |
| 22 | `projects` | Tenant #1350 | PK `project_id` 400; UQ `(org, project_id)` 656 | Direct, non-null | 656 (1700) |
| 23 | `project_milestones` | Tenant #1350 | PK `milestone_id` 400; IX `(org, project_id, status, due_date, milestone_id)` 1186 | Direct, non-null | 1186 (1700) |
| 24 | `project_deliverable_targets` | Tenant #1350 | PK `deliverable_target_id` 400; UQ identity `(project_id, workflow_id, workflow_version, output_name)` 1600 | Direct, non-null | 1600 (1700) |
| 25 | `project_subresource_idempotency` | Tenant #1350 | PK `idempotency_row_id` 8; UQ `(org, key_version, key_hash)` 292 | Direct, non-null | 292 (1700) |
| 26 | `project_uploads` | Tenant #1350 | PK `upload_row_id` 8; UQ identity `(org, project_id, artifact_id)` 1056 | Direct, non-null | 1056 (1700) |
| 27 | `runs` | Tenant #1351 | PK `run_id` 256; UQ `(org, run_id)` 512; UQ request key `(org, request_key)` 512; IX `(org, project_id, status)` 720 | Direct, non-null | 720 (1700) |
| 28 | `run_steps` | Tenant #1351 | PK `(org, run_id, step_id, attempt)` 772 | Direct, non-null | 772 (900) |
| 29 | `run_events` | Tenant #1351 | PK `(org, run_id, sequence)` 516 | Direct, non-null | 516 (900) |
| 30 | `run_leases` | Tenant #1351 | PK `(org, run_id)` 512 | Direct, non-null | 512 (900) |
| 31 | `run_feedback` | Tenant #1351 | PK `(org, run_id, step_id)` 768 | Direct, non-null | 768 (900) |
| 32 | `approvals` | Tenant #1351 | PK `(org, run_id, step_id, round)` 772 | Direct, non-null | 772 (900) |
| 33 | `approval_rounds` | Tenant #1351 | PK `approval_round_id` 256; UQ `(org, run_id, step_id, round)` 772 | Direct, non-null | 772 (1700) |
| 34 | `run_artifacts` | Tenant #1351 | PK `(org, run_id, step_id, attempt, slot)` 900 | Direct, non-null | 900 (900) |
| 35 | `project_artifacts` | Tenant #1352 | PK `artifact_row_id` 8; UQ owner `(org, project_id, artifact_id, version)` 1172; filtered UQ run-step `(org, run_id, step_id, attempt, slot)` 900 | Direct, non-null | 1172 (1700) |
| 36 | `project_artifact_edges` | Tenant #1352 | PK `edge_row_id` 8; UQ identity `(org, project_id, child, child_version, parent, parent_version)` 1688 | Direct, non-null | 1688 (1700) |
| 37 | `artifact_decisions` | Tenant #1352 | PK `decision_row_id` 8; UQ identity `(org, project_id, artifact_id, version)` 1172 | Direct, non-null | 1172 (1700) |
| 38 | `artifact_ratings` | Tenant #1352 | PK `rating_id` 8; IX family `(org, project_id, artifact_id, version)` 1172 | Direct, non-null | 1172 (1700) |
| 39 | `artifact_revisions` | Tenant #1352 | PK `revision_id` 256; IX family `(org, project_id, artifact_id, created_at)` 1234 | Direct, non-null | 1234 (1700) |
| 40 | `artifact_active_versions` | Tenant #1352 | PK `active_version_row_id` 8; UQ identity `(org, project_id, artifact_id)` 1168 | Direct, non-null | 1168 (1700) |
| 41 | `diagnostic_occurrences` | Tenant #1352 | PK `occurrence_id` 256; max IX `(org, fingerprint_version, fingerprint, created_at)` 642 | Direct, non-null | 642 (1700) |
| 42 | `qa_reports` | Tenant #1353 | Planned PK `report_id` 256; UQ `(org, report_id)` 512 | Direct, non-null (planned) | 512 (1700) |
| 43 | `qa_judgments` | Tenant #1353 | Planned PK `judgment_id` 256; UQ `(org, judgment_id)` 512 | Direct, non-null (planned) | 512 (1700) |
| 44 | `qa_calibrations` | Tenant #1353 | Planned PK `calibration_id` 256; UQ `(org, calibration_id)` 512 | Direct, non-null (planned) | 512 (1700) |
| 45 | `qa_reviews` | Tenant #1353 | Planned PK `review_id` 256; UQ `(org, review_id)` 512 | Direct, non-null (planned) | 512 (1700) |
| 46 | `batches` | Tenant #1353 | Planned PK `batch_id` 256; UQ `(org, batch_id)` 512 | Direct, non-null (planned) | 512 (1700) |
| 47 | `batch_runs` | Tenant #1353 | Planned PK `(org, batch_id, run_id)` 768 | Direct, non-null (planned) | 768 (900) |

Maximum clustered key width for the 41 implemented tables is **900 bytes**
(`run_artifacts`); maximum nonclustered key width is **1688 bytes**
(`project_artifact_edges` identity), with `project_deliverable_targets` at
1600 bytes. Both are within SQL Server limits. `project_deliverable_targets`
keeps its identity unique key without `organization_id` because `project_id`
is globally unique in the tenant database; the separate organization-leading
`project_id, target_date, deliverable_target_id` index serves tenant queries.
The provider's live SQL Server tests assert these limits, the 292-byte
idempotency index, 200-character project/milestone/artifact/route/actor/resource
values, and the full natural-key collision fail-closed behavior through the
hosted repository.
