# Phase 1 raw-store SQL Server evidence (2027-01-01)

Branch: `feature/phase1-raw-store`. Scope: issues #1343 through #1352
(`P1RAW-01`..`P1RAW-10`). Base: `main` at `1be63494`.

This evidence is from local checks on Windows with SQL Server 2022 in Docker
(`mcr.microsoft.com/mssql/server:2022-latest`, Developer edition, local port
14334) and the repository SQLite test suite. Live CI will rerun the same
tests in the `raw-store-sqlserver` job; remote workflows are manually disabled
in this repository, so the job result is not claimed here.

## Live SQL Server tests

Command:

```text
env STORYFORGE_TEST_SQLSERVER_HOST=127.0.0.1
    STORYFORGE_TEST_SQLSERVER_PORT=14334
    STORYFORGE_TEST_SQLSERVER_USERNAME=sa
    STORYFORGE_TEST_SQLSERVER_PASSWORD=<local test password>
    STORYFORGE_TEST_SQLSERVER_DATABASE=StoryForgeRawTest
    dotnet test tests/StoryForge.Tests/StoryForge.Tests.csproj
    --filter FullyQualifiedName~RawStoreSqlServerTests
```

Result: **16 passed, 0 failed, 0 skipped**.

Tests cover:

1. Fresh platform and tenant databases initialize with 9 platform tables and
   32 tenant tables (plus one ledger table each), validate, and a second
   initialize returns `Current`.
2. Owner/migration login initializes fresh databases and validates; the
   tenant application login is denied initialization and cannot validate the
   protected ledger.
3. Exact role grants and denials (36 platform table grants, 128 tenant table
   grants, ledger denials, cross-role schema denials, no database application
   grants, owner `CONTROL`), plus live tenant-only/platform-only login
   isolation and failed cross-database queries.
4. Tenant RLS set/change/clear context behavior, no-context zero-row read and
   blocked insert, case-mismatched context denial, cross-tenant insert block,
   same-context update move to another organization blocked, hidden
   update/delete, and cross-tenant parent FK failure (SQL Server 547).
5. Every one of the 32 tenant tables has a direct non-null organization key
   and one filter + two block predicates by predicate type (32 filter + 64
   block; 96 predicates); the platform database has no security policy.
6. Index key-width limits, the 292-byte idempotency hash index, 200-character
   idempotency key insert, duplicate hash rejection (2601/2627), over-length
   rejection and collision fail-closed helper checks.
7. Hosted artifact ownership: organization-level and project-level
   `project_artifacts` rows both keep a non-null org key; invalid report
   generation check fails; unscoped NULL-org diagnostics fail; explicit-org
   diagnostics pass.
8. `user_logins.login_name` CI_AS_SC case-insensitive uniqueness/lookup,
   accent-sensitive lookup, trailing-space CHECK, BIN2 identifier comparisons,
   and no CI_AS_SC on `users`.
9. Validator fail-closed drift: dropped security policy, dropped idempotency
   hash index, dropped FK, dropped CHECK, dropped filtered index, same-name
   wrong FK columns, same-name wrong CHECK expression, same-token CHECK with
   changed grouping, same-name wrong default expression, same-name wrong
   filtered predicate, unexpected included index column, changed collation,
   revoked table grant and over-limit key creation all fail closed or are
   rejected by SQL Server.
10. Separate-database options reject the same database for platform and
    tenant.
11. Eight concurrent initializers using separate connections yield one
    `Created` and seven `Current` (the platform application lock is held across
    both baselines; no in-process gate is used); a contended application lock
    times out after 10 seconds with `schema_lock_timeout` and creates no tables.
12. Pooled-connection session context is cleared and does not leak rows across
    physical connection reuse.
13. Tenant and platform roles cannot read the other database or alter schema;
    the tenant app role cannot disable or drop the RLS policy.
14. Maximum 200-character domain values insert for project, milestone, upload,
    artifact, edge, decision and active-version rows; BIN2 case-sensitive `LIKE`
    and ordering and a case-variant enum CHECK failure are verified.
15. Eight concurrent hosted idempotency repository writes yield one `Created`
    and seven `Replayed`; tampering with the stored natural key beside the hash
    fails closed on replay.
16. Organization security and connection slices enforce direct org keys,
    composite FKs, cross-tenant FK rejection, filtered active grant uniqueness
    and active role/invitation uniqueness.

## SQLite and architecture regression

The SQLite construct changes (#1344, #1346) keep the self-hosted schema and
behavior. Targeted raw-store store tests were run without the live SQL Server
environment variables:

```text
dotnet test tests/StoryForge.Tests/StoryForge.Tests.csproj --nologo --no-build
  --filter "FullyQualifiedName~ProjectStoreTests|FullyQualifiedName~ProjectDatedRecordTests|FullyQualifiedName~ProjectStorageTests|FullyQualifiedName~ProjectBackupDiagnosticsTests|FullyQualifiedName~ArtifactStoreTests|FullyQualifiedName~QaStoreTests|FullyQualifiedName~OAuthMcpTests|FullyQualifiedName~AgentRbacTests|FullyQualifiedName~WorkflowRunPaginationTests|FullyQualifiedName~WorkflowRunServiceTests|FullyQualifiedName~ApprovalDueDateTests|FullyQualifiedName~RawStoreSqlServerCatalogueTests"
```

Result: **113 passed, 0 failed, 0 skipped**.

The three `RawStoreSqlServerCatalogueTests` checks cover the typed 41-table
catalogue invariants (key widths, counts, idempotency surrogate and index), the
expression normalizer's grouping/literal behavior, and the exact alignment of
the 41 implemented key-width documentation rows, row order, planned row widths
and maximum-width prose with the catalogue. The
schema DDL and validator now read from that shared catalogue; the 16 live SQL
Server tests above were rerun against the generated schema and the stronger
definition checks and still pass.

The architecture boundary suite was run separately:

```text
dotnet test tests/StoryForge.Tests/StoryForge.Tests.csproj --nologo --no-build
  --filter FullyQualifiedName~ArchitectureBoundaryTests
```

Result: **16 passed, 0 failed, 0 skipped**.

A broader web-host filter was also tried; it hit existing HTTP host timeout
failures (GatewayTimeout/ServiceUnavailable) in long-running API tests that
are outside the raw-store scope, so the CI regression filter uses the focused
raw-store classes above, including `WorkflowRunServiceTests` (36 tests) for the
step-ordering change, plus the architecture boundary suite.

Documentation link check (`python scripts/check_docs_links.py`) exited 0, and
`git diff --check` reported no whitespace errors.

## Key-width slice 0 (#1343)

The #1298 proof reported slice 0 as BLOCKED on
`project_subresource_idempotency`. The new provider baseline resolves that
slice with a 292-byte `(organization_id, key_version, key_hash)` unique index,
a bigint identity surrogate primary key, the complete natural key on the row
and a fail-closed collision comparison used by the hosted repository. The
live tests pass the max-length, insert, concurrent replay, tamper/collision and
length checks. This is a slice-level rerun, not a full #1298 pooled proof
rerun; no managed RDS, live IdP or customer traffic proof is claimed.

## Limits

- No pooled hosted routes are enabled and no hosted application traffic uses
  this provider yet; the slice is schema, roles, RLS, validator, idempotency
  repository and helper contracts plus tests.
- The six QA/batch tables (#1353) remain SQLite-only and appear in the key
  catalogue as planned hosted keys.
- `ProjectBackup` remains self-hosted SQLite with its existing `ATTACH`
  restore path; hosted backup/export is #1355. SQLite stores keep their
  self-hosted `PRAGMA table_info` checks; the hosted provider validator uses
  SQL Server catalog views.
- No hosted data backfill from SQLite exists in these slices; the provider
  applies a fresh baseline only.
