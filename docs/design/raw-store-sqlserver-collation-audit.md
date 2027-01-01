# Raw-store SQL Server collation and case audit

Issue #1344 audits every raw-store character column, comparison and RLS
predicate for the SQL Server provider. The self-hosted SQLite schema and
behavior stay unchanged.

## Rule

| Data class | SQL Server rule | Notes |
|---|---|---|
| Identifiers, keys, hashes, tokens, nonces, status, enum and kind values | `COLLATE Latin1_General_100_BIN2` | Case-sensitive and byte-order deterministic, matching SQLite `BINARY`/`=` defaults. Every character column declares its own collation; no column uses the database default. |
| `user_logins.login_name` | `COLLATE Latin1_General_100_CI_AS_SC` | The only intentional case-insensitive unique lookup, matching the self-hosted `COLLATE NOCASE` rule. |
| JSON, messages, titles, notes, descriptions, paths and other payload text | `COLLATE Latin1_General_100_BIN2` | Payload columns are not compared case-insensitively; explicit BIN2 avoids database-default dependence. |

The provider's catalog validator checks every `nvarchar`/`varchar`/`nchar`/
`char` column in both databases. All columns must be
`Latin1_General_100_BIN2`, except `platform.user_logins.login_name`, which must
be `Latin1_General_100_CI_AS_SC`. A mismatch fails validation closed.

## Tables and columns

The platform database has 9 tables and the tenant database has 38 tables. The
provider schema in `RawStoreSqlServerSchema` applies the rule to every text
column; the table below lists the audited surfaces.

| Group | Tables | Character columns | Result |
|---|---|---|---|
| Platform identity (#1347) | `users`, `user_logins`, `owners`, `user_preferences`, `sessions`, `api_tokens`, `pairing_codes`, `user_active_organizations`, `organizations` | All IDs, hashes, token prefixes, scopes, kinds, statuses, names and timestamps | BIN2; exception `user_logins.login_name` = CI_AS_SC |
| Organization security (#1348) | `role_assignments`, `service_identities`, `service_identity_tokens`, `organization_invitations`, `organization_agents`, `organization_agent_revisions`, `oauth_authorization_codes`, `oauth_mcp_tokens`, `mcp_delegations` | All scope/principal/role IDs, token hashes, prefixes, invitations, agent IDs, instructions, OAuth hashes, scopes and audiences | BIN2 |
| Connections (#1349) | `service_connections`, `project_connection_grants`, `project_connection_defaults` | Connection IDs, owner/user IDs, service kinds, auth schemes, secret refs, operations JSON, statuses | BIN2 |
| Projects and dated records (#1350) | `projects`, `project_milestones`, `project_deliverable_targets`, `project_subresource_idempotency`, `project_uploads` | Project/milestone/target IDs, statuses, time zones, workflow IDs/versions, output names, route keys, idempotency keys and fingerprints, file metadata | BIN2 |
| Runs, approvals and artifacts (#1351) | `runs`, `run_steps`, `run_events`, `run_leases`, `run_feedback`, `approvals`, `approval_rounds`, `run_artifacts` | Run/step IDs, workflow and provider/model IDs, statuses, event types, decisions, actors, media types, sources, slots | BIN2 |
| Artifacts, reviews and diagnostics (#1352) | `project_artifacts`, `project_artifact_edges`, `artifact_decisions`, `artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, `diagnostic_occurrences` | Artifact IDs/types/statuses, hashes, producer kinds and report-generation IDs, verdicts, roles, revision actors, severity/category/boundary/operation/code/fingerprint/trace IDs | BIN2 |
| QA and batches (#1353) | `qa_reports`, `qa_judgments`, `qa_calibrations`, `qa_reviews`, `batches`, `batch_runs` | Report/judgment/calibration/review/batch/run IDs, models, results, decisions, actors, workflow IDs/versions | BIN2 |

## Comparisons and constraints

- Status and enum CHECK constraints compare columns that carry BIN2, so
  `'open'`, `'completed'`, `'cancelled'`, role IDs (`owner`, `administrator`,
  `manager`, `contributor`, `viewer`), scope/principal types, invitation
  statuses and artifact producer kinds are case-sensitive like SQLite.
- Filtered unique indexes use exact BIN2 comparisons:
  `revoked_at IS NULL`, `status = 'pending'`, `request_key IS NOT NULL`, and the
  artifact run/step/attempt filter.
- `user_logins.login_name` keeps a single unique index under CI_AS_SC, so
  `Alice@Example.COM` and `alice@example.com` collide. Lookup with
  `WHERE login_name = @login` uses the column collation; the test verifies a
  different-case query finds the row and a duplicate fails with SQL Server
  2601/2627.
- All other column comparisons, including hash and token lookups, use BIN2:
  `WHERE user_id = N'USER_ALICE'` does not match `user_alice`.
- Composite foreign keys and organization-leading indexes compare
  `organization_id` under BIN2.

## RLS predicate and session context

The tenant predicate is schema-bound:

```sql
CREATE OR ALTER FUNCTION dbo.fn_storyforge_raw_tenant_predicate
    (@organization_id nvarchar(128))
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN (
    SELECT 1 AS [allowed]
    WHERE @organization_id IS NOT NULL
      AND @organization_id COLLATE Latin1_General_100_BIN2 <> N''
      AND @organization_id COLLATE Latin1_General_100_BIN2
          = CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128))
);
```

The comparison is explicitly BIN2 on both sides. `SESSION_CONTEXT` returns
`sql_variant`; the cast to `nvarchar(128)` is explicit and the predicate's
`@organization_id` parameter carries the column's BIN2 collation. A null or
empty context matches no rows. The security policy adds a filter predicate and
`AFTER INSERT` / `AFTER UPDATE` block predicates to all 38 tenant tables.

`RawStoreTenantContext.SetAsync` validates the organization and optional actor
keys (non-empty, at most 128 characters, no control characters) before calling
`sp_set_session_context`; `ClearAsync` sets both keys to NULL. The live RLS
test checks set, change, clear, cross-tenant read/write denial and missing
context denial.

## Case, accent, space, length, search and ordering behavior

- **ASCII and Unicode case:** `CI_AS_SC` is case-insensitive for ASCII and
  Unicode letters (`José` matches `josé`); `BIN2` is case-sensitive for all
  letters (`proj_alpha` and `proj_Alpha` are distinct project IDs).
- **Accents:** both `CI_AS_SC` and `BIN2` are accent-sensitive. `José` and
  `Jose` are different login names; accent-only variants do not match.
- **Trailing spaces:** SQL Server comparisons ignore trailing spaces for every
  collation, while SQLite `NOCASE` distinguishes `'Alice '` from `'Alice'`.
  The hosted `user_logins.login_name` therefore has
  `CK_user_logins_login_name_trimmed` (`DATALENGTH(login_name) =
  DATALENGTH(LTRIM(RTRIM(login_name)))` and `LEN(login_name) > 0`), so a
  trailing/leading-space login is rejected instead of silently colliding.
  Other identifiers are trimmed by domain validation before storage, and
  artifact IDs reject whitespace; no valid domain input carries trailing
  spaces into a BIN2 key.
- **`LEN` versus `LENGTH`:** SQL Server `LEN` ignores trailing spaces and
  counts UTF-16 code units; `DATALENGTH` counts bytes (2 per `nvarchar`
  character); SQLite `LENGTH` counts characters for text. The schema uses
  `LEN` only for the report-generation non-empty check; the login rule uses
  `DATALENGTH`/`LTRIM`/`RTRIM` so trailing spaces are detected.
- **`LIKE` and search:** there is no case-insensitive search collation. `LIKE`
  on BIN2 columns is case-sensitive and uses the column's binary sort; the
  provider has no `CI_AS` display/search column. The only CI rule is the
  `user_logins.login_name` unique lookup.
- **Ordering:** BIN2 keys order by byte/code-point order (uppercase before
  lowercase; SQLite BINARY is byte-oriented UTF-8 while SQL Server BIN2 is
  UTF-16 code-unit order). `CI_AS_SC` ordering for login names is
  case-insensitive and accent-sensitive culture order. Store queries that need
  domain order use explicit keys/timestamps, not collation-only ordering.
- **Enums, hashes, filtered indexes and RLS:** CHECK constraints on BIN2 enum
  columns reject case variants (`Open` fails where `open` is allowed); hash,
  token and fingerprint columns stay BIN2; filtered-index predicates compare
  BIN2 columns (`status = 'pending'`, `revoked_at IS NULL`); RLS compares
  `organization_id` to the session context with explicit BIN2, so an
  upper-case context does not match a lower-case organization key.

## SQLite compatibility (#1344)

The two existing SQLite `COLLATE NOCASE` paths were centralized in
`CronusFlow.App.Security.LoginNameRules`:

- `SecurityStore.Rbac.cs` uses `LoginNameRules.SqliteCollation` in the
  `user_logins.login_name` schema.
- `SecurityStore.Rbac.Users.cs` uses the same constant in the login lookup.

`LoginNameRules.SqlServerCollation` records the SQL Server counterpart
(`Latin1_General_100_CI_AS_SC`) beside it. The self-hosted SQLite schema and
case-insensitive login behavior are unchanged.

## Verification

The live SQL Server test
`Login_name_uses_ci_as_sc_and_other_character_columns_use_bin2` checks
CI_AS_SC uniqueness, case-insensitive lookup, accent-sensitive lookup,
trailing-space rejection, BIN2 identifier comparison and the absence of
CI_AS_SC on `users`. `Maximum_domain_key_lengths_fit_for_projects_dated_records_and_artifacts`
checks BIN2 case-sensitive `LIKE` and binary ordering, and that a differently
cased enum value fails the CHECK constraint. `Tenant_rls_filters_and_blocks_writes_until_context_is_set_and_clears`
checks that an upper-case context does not match the organization key. The
catalog validator checks every character column on both databases, and the
SQLite regression suite checks the unchanged login and raw-store behavior.
