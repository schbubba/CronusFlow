# Raw-store SQL Server key widths and the 47-table catalogue

Issue #1343 makes every raw-store key fit the SQL Server 2022 limits before the
hosted raw-store slices proceed. This catalogue covers all 47 raw-store tables
from the inventory in [raw-store isolation](saas-raw-store-isolation.md) §8.
The baseline created by the new provider covers all 47 tables ported by #1347
through #1353: 41 tables from #1347 through #1352 and the six QA/batch tables
of #1353.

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
- All 38 tenant tables have a direct, non-null `organization_id nvarchar(128)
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
database; tenant tables live in the tenant data database. All 47 rows are
generated from the typed SQL Server catalogue
(`RawStoreSqlServerCatalogue.cs`), and
`RawStoreSqlServerCatalogueTests.Key_width_documentation_rows_match_the_catalogue`
fails when a row stops matching the catalogue.

| # | Table | Store / group | Primary key and main unique keys | Organization key | Max key width (limit) |
|---:|---|---|---|---|---:|
| 1 | `users` | Platform #1347 | PK `PK_users` (`user_id`) 256 | Platform scope | 256 (900) |
| 2 | `user_logins` | Platform #1347 | PK `PK_user_logins` (`user_id`) 256; UQ `UQ_user_logins_login_name` (`login_name`) 512 | Platform scope | 512 (1700) |
| 3 | `owners` | Platform #1347 | PK `PK_owners` (`id`) 4 | Platform scope | 4 (900) |
| 4 | `user_preferences` | Platform #1347 | PK `PK_user_preferences` (`user_id`) 256 | Platform scope | 256 (900) |
| 5 | `sessions` | Platform #1347 | PK `PK_sessions` (`id_hash`) 256 | Optional platform/user reference | 256 (900) |
| 6 | `api_tokens` | Platform #1347 | PK `PK_api_tokens` (`token_id`) 256; UQ `UQ_api_tokens_hash` (`hash`) 512 | Optional platform/user reference | 512 (1700) |
| 7 | `pairing_codes` | Platform #1347 | PK `PK_pairing_codes` (`code_hash`) 256 | Optional platform/user reference | 256 (900) |
| 8 | `user_active_organizations` | Platform #1347 | PK `PK_user_active_organizations` (`user_id`) 256 | Platform scope | 256 (900) |
| 9 | `organizations` | Platform #1347 | PK `PK_organizations` (`organization_id`) 256 | Platform scope | 256 (900) |
| 10 | `role_assignments` | Tenant #1348 | PK `PK_role_assignments` (`assignment_id`) 256; filtered UQ `UX_role_assignments_active` (`organization_id`, `scope_type`, `scope_id`, `principal_type`, `principal_id`, `role_id`) 960 | Direct, non-null | 960 (1700) |
| 11 | `service_identities` | Tenant #1348 | PK `PK_service_identities` (`service_identity_id`) 256; UQ `UQ_service_identities_org_identity` (`organization_id`, `service_identity_id`) 512 | Direct, non-null | 512 (1700) |
| 12 | `service_identity_tokens` | Tenant #1348 | PK `PK_service_identity_tokens` (`token_id`) 256; UQ `UQ_service_identity_tokens_org_hash` (`organization_id`, `hash`) 768 | Direct, non-null | 768 (1700) |
| 13 | `organization_invitations` | Tenant #1348 | PK `PK_organization_invitations` (`invitation_id`) 256; filtered UQ `UX_organization_invitations_active` (`organization_id`, `invited_user_id`) 512; max IX `IX_organization_invitations_user` (`organization_id`, `invited_user_id`, `status`) 576 | Direct, non-null | 576 (1700) |
| 14 | `organization_agents` | Tenant #1348 | PK `PK_organization_agents` (`agent_id`) 256; UQ `UQ_organization_agents_org_agent` (`organization_id`, `agent_id`) 512; UQ `UQ_organization_agents_identity` (`organization_id`, `service_identity_id`) 512 | Direct, non-null | 512 (1700) |
| 15 | `organization_agent_revisions` | Tenant #1348 | PK `PK_organization_agent_revisions` (`organization_id`, `agent_id`, `revision`) 516 | Direct, non-null | 516 (900) |
| 16 | `oauth_authorization_codes` | Tenant #1348 | PK `PK_oauth_authorization_codes` (`code_hash`) 256; max IX `IX_oauth_authorization_codes_org_expires` (`organization_id`, `expires_at`) 322 | Direct, non-null | 322 (1700) |
| 17 | `oauth_mcp_tokens` | Tenant #1348 | PK `PK_oauth_mcp_tokens` (`token_id`) 256; UQ `UQ_oauth_mcp_tokens_org_hash` (`organization_id`, `token_hash`) 512 | Direct, non-null | 512 (1700) |
| 18 | `mcp_delegations` | Tenant #1348 | PK `PK_mcp_delegations` (`delegation_id`) 256; UQ `UQ_mcp_delegations_org_hash` (`organization_id`, `delegation_hash`) 512 | Direct, non-null | 512 (1700) |
| 19 | `service_connections` | Tenant #1349 | PK `PK_service_connections` (`connection_id`) 256; UQ `UQ_service_connections_org_secret_ref` (`organization_id`, `secret_ref`) 768; UQ `UQ_service_connections_org_connection` (`organization_id`, `connection_id`) 512 | Direct, non-null | 768 (1700) |
| 20 | `project_connection_grants` | Tenant #1349 | PK `PK_project_connection_grants` (`grant_id`) 256; filtered UQ `UX_project_connection_grants_active` (`organization_id`, `project_id`, `connection_id`) 912 | Direct, non-null | 912 (1700) |
| 21 | `project_connection_defaults` | Tenant #1349 | PK `PK_project_connection_defaults` (`organization_id`, `project_id`, `service_kind`) 784 | Direct, non-null | 784 (900) |
| 22 | `projects` | Tenant #1350 | PK `PK_projects` (`project_id`) 400; UQ `UQ_projects_org_project` (`organization_id`, `project_id`) 656 | Direct, non-null | 656 (1700) |
| 23 | `project_milestones` | Tenant #1350 | PK `PK_project_milestones` (`milestone_id`) 400; max IX `IX_project_milestones_project_due` (`organization_id`, `project_id`, `status`, `due_date`, `milestone_id`) 1186 | Direct, non-null | 1186 (1700) |
| 24 | `project_deliverable_targets` | Tenant #1350 | PK `PK_project_deliverable_targets` (`deliverable_target_id`) 400; UQ `UQ_project_deliverable_targets_identity` (`project_id`, `workflow_id`, `workflow_version`, `output_name`) 1600 | Direct, non-null | 1600 (1700) |
| 25 | `project_subresource_idempotency` | Tenant #1350 | PK `PK_project_subresource_idempotency` (`idempotency_row_id`) 8; UQ `UX_project_subresource_idempotency_key` (`organization_id`, `key_version`, `key_hash`) 292; max IX `IX_project_subresource_idempotency_expiry` (`organization_id`, `expires_at`) 322 | Direct, non-null | 322 (1700) |
| 26 | `project_uploads` | Tenant #1350 | PK `PK_project_uploads` (`upload_row_id`) 8; UQ `UX_project_uploads_identity` (`organization_id`, `project_id`, `artifact_id`) 1056 | Direct, non-null | 1056 (1700) |
| 27 | `runs` | Tenant #1351 | PK `PK_runs` (`run_id`) 256; UQ `UQ_runs_org_run` (`organization_id`, `run_id`) 512; filtered UQ `UX_runs_org_request_key` (`organization_id`, `request_key`) 512; max IX `IX_runs_project_status` (`organization_id`, `project_id`, `status`) 720 | Direct, non-null | 720 (1700) |
| 28 | `run_steps` | Tenant #1351 | PK `PK_run_steps` (`organization_id`, `run_id`, `step_id`, `attempt`) 772 | Direct, non-null | 772 (900) |
| 29 | `run_events` | Tenant #1351 | PK `PK_run_events` (`organization_id`, `run_id`, `sequence`) 516 | Direct, non-null | 516 (900) |
| 30 | `run_leases` | Tenant #1351 | PK `PK_run_leases` (`organization_id`, `run_id`) 512 | Direct, non-null | 512 (900) |
| 31 | `run_feedback` | Tenant #1351 | PK `PK_run_feedback` (`organization_id`, `run_id`, `step_id`) 768 | Direct, non-null | 768 (900) |
| 32 | `approvals` | Tenant #1351 | PK `PK_approvals` (`organization_id`, `run_id`, `step_id`, `round`) 772 | Direct, non-null | 772 (900) |
| 33 | `approval_rounds` | Tenant #1351 | PK `PK_approval_rounds` (`approval_round_id`) 256; UQ `UQ_approval_rounds_run_step_round` (`organization_id`, `run_id`, `step_id`, `round`) 772 | Direct, non-null | 772 (1700) |
| 34 | `run_artifacts` | Tenant #1351 | PK `PK_run_artifacts` (`organization_id`, `run_id`, `step_id`, `attempt`, `slot`) 900 | Direct, non-null | 900 (900) |
| 35 | `project_artifacts` | Tenant #1352 | PK `PK_project_artifacts` (`artifact_row_id`) 8; UQ `UX_project_artifacts_owner_version` (`organization_id`, `project_id`, `artifact_id`, `version`) 1060; filtered UQ `UX_project_artifacts_run_step_attempt_slot` (`organization_id`, `run_id`, `step_id`, `attempt`, `slot`) 900 | Direct, non-null | 1060 (1700) |
| 36 | `project_artifact_edges` | Tenant #1352 | PK `PK_project_artifact_edges` (`edge_row_id`) 8; UQ `UQ_project_artifact_edges_identity` (`organization_id`, `project_id`, `child_artifact_id`, `child_version`, `parent_artifact_id`, `parent_version`) 1464 | Direct, non-null | 1464 (1700) |
| 37 | `artifact_decisions` | Tenant #1352 | PK `PK_artifact_decisions` (`decision_row_id`) 8; UQ `UX_artifact_decisions_identity` (`organization_id`, `project_id`, `artifact_id`, `version`) 1060 | Direct, non-null | 1060 (1700) |
| 38 | `artifact_ratings` | Tenant #1352 | PK `PK_artifact_ratings` (`rating_id`) 8; max IX `IX_artifact_ratings_family` (`organization_id`, `project_id`, `artifact_id`, `version`) 1060 | Direct, non-null | 1060 (1700) |
| 39 | `artifact_revisions` | Tenant #1352 | PK `PK_artifact_revisions` (`revision_id`) 256; max IX `IX_artifact_revisions_family` (`organization_id`, `project_id`, `artifact_id`, `created_at`) 1122 | Direct, non-null | 1122 (1700) |
| 40 | `artifact_active_versions` | Tenant #1352 | PK `PK_artifact_active_versions` (`active_version_row_id`) 8; UQ `UX_artifact_active_versions_identity` (`organization_id`, `project_id`, `artifact_id`) 1056 | Direct, non-null | 1056 (1700) |
| 41 | `diagnostic_occurrences` | Tenant #1352 | PK `PK_diagnostic_occurrences` (`occurrence_id`) 256; max IX `IX_diagnostic_occurrences_org_workflow` (`organization_id`, `workflow_id`, `created_at`) 722 | Direct, non-null | 722 (1700) |
| 42 | `qa_reports` | Tenant #1353 | PK `PK_qa_reports` (`report_id`) 256; UQ `UQ_qa_reports_org_report` (`organization_id`, `report_id`) 512 | Direct, non-null | 512 (1700) |
| 43 | `qa_judgments` | Tenant #1353 | PK `PK_qa_judgments` (`judgment_id`) 256; UQ `UQ_qa_judgments_org_judgment` (`organization_id`, `judgment_id`) 512 | Direct, non-null | 512 (1700) |
| 44 | `qa_calibrations` | Tenant #1353 | PK `PK_qa_calibrations` (`calibration_id`) 256; UQ `UQ_qa_calibrations_org_calibration` (`organization_id`, `calibration_id`) 512 | Direct, non-null | 512 (1700) |
| 45 | `qa_reviews` | Tenant #1353 | PK `PK_qa_reviews` (`review_id`) 256; UQ `UQ_qa_reviews_org_review` (`organization_id`, `review_id`) 512 | Direct, non-null | 512 (1700) |
| 46 | `batches` | Tenant #1353 | PK `PK_batches` (`batch_id`) 256; UQ `UQ_batches_org_batch` (`organization_id`, `batch_id`) 512 | Direct, non-null | 512 (1700) |
| 47 | `batch_runs` | Tenant #1353 | PK `PK_batch_runs` (`organization_id`, `batch_id`, `run_id`) 768 | Direct, non-null | 768 (900) |

Maximum clustered key width for the 47 implemented tables is **900 bytes**
(`run_artifacts`); maximum nonclustered key width is **1600 bytes**
(`project_deliverable_targets` identity), with `project_artifact_edges` at
1464 bytes. Both are within SQL Server limits. `project_deliverable_targets`
keeps its identity unique key without `organization_id` because `project_id`
is globally unique in the tenant database; the separate organization-leading
`project_id, target_date, deliverable_target_id` index serves tenant queries.
The provider's live SQL Server tests assert these limits, the 292-byte
idempotency index, 200-character project/milestone/artifact/route/actor/resource
values, and the full natural-key collision fail-closed behavior through the
hosted repository.
