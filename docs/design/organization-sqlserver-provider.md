# Organization SQL Server EF provider path

Issue #1313 adds an optional SQL Server EF Core schema path for the Organization
module. The default host and the SQLite/PostgreSQL paths do not reference the
new provider project.

## Provider path

- Project: `dotnet/src/CronusFlow.Organization.Data.SqlServer` (not referenced by
  `CronusFlow.App` or `CronusFlow.Data`).
- Host configuration: `OrganizationSqlServerOptions` with host, port, database,
  username and password. Passwords and connection strings stay inside the
  provider assembly.
- Entry points: `OrganizationSqlServerModuleDatabase.InitializeAsync` creates or
  validates the module schema, and
  `OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync` validates it
  without changing it. Both are idempotent. `InitializeAsync` throws a
  `CronusFlowSchemaException` for invalid schema or lock failure;
  `ValidateCurrentSchemaAsync` returns a failed `CronusFlowSchemaValidation`
  result without changing the database.
  `ProvisionRolesAsync` creates the SQL Server roles and, when the schema
  already exists, applies the least-privilege table and database permissions.
- Role provisioning and schema mutation require the separate owner/migration
  role (`storyforge_organization_owner`, `db_owner`, or `sysadmin`). Other
  callers fail with `schema_permission_denied` on initialization and role
  provisioning, and get a failed validation result on validation.
- Initialization takes a session-scoped SQL Server application lock with
  `sp_getapplock` (`LockTimeoutMilliseconds = 10_000`). If the lock cannot be
  acquired, initialization fails with `schema_lock_busy` and creates no tables.

## Roles and permissions

`D-SaaS-RAW-1a`, the SaaS architecture §5.3.1 role boundary and the security
model §3.3 require separate platform, migration and tenant roles:

- `storyforge_organization_owner` is the owner/migration role. It is not a
  member of `db_owner` or `sysadmin`. It has schema control, `CONTROL` on the
  database (required by SQL Server to issue database-level `DENY`) and the
  database permissions needed to create schema objects, roles and security
  policies, and to grant or deny permissions. It can initialize, validate and
  migrate the schema.
- `storyforge_tenant_app` is the tenant application role. It receives DML on
  the 32 Organization tenant tables only, plus explicit `DENY` on
  `storyforge_schema` DML, database DDL and metadata permissions (`ALTER ANY
  SECURITY POLICY`, `ALTER ANY ROLE`, `ALTER ANY SCHEMA`, `CREATE TABLE`,
  `CREATE VIEW`, `CREATE FUNCTION`, `CREATE PROCEDURE`, `CREATE TYPE`,
  `CREATE SYNONYM`, `VIEW DEFINITION`) and `DENY ALTER` on `SCHEMA::dbo`. It is
  not a table owner, `db_owner` or `sysadmin`. Row-level security filters and
  blocks tenant rows; the role cannot read or write platform template rows.
- `storyforge_platform` is the platform role. It receives DML on the 16
  platform template tables only. It gets the same `storyforge_schema`,
  database DDL and metadata denials as the tenant role, and has no grant on
  tenant-only tables.

A fresh `InitializeAsync` creates missing roles and applies the permissions
inside the schema-creation path. For an existing schema, call
`ProvisionRolesAsync` under the owner/migration role to apply roles and
permissions. `ProvisionRolesAsync` also repairs missing owner-role grants when
called by `db_owner` or `sysadmin`; repairing an owner role that has no grants
requires that external administrator because the role cannot grant missing
privileges to itself. Schema validation checks the role catalog, role
separation, exact object grants and explicit denials, and fails on missing or
extra permissions.

## Schema objects

The provider-neutral EF model stays in `CronusFlow.Organization.Data`. The
optional provider's model customizer applies translated SQL Server check
expressions, computed columns and filtered/expression indexes without changing
the SQLite model. The optional provider adds 47 triggers, the schema-bound
tenant predicate function, and the `TenantIsolationPolicy` security policy.
Validation reads `sys.tables`, `sys.columns`, defaults, keys, indexes, foreign
keys, check constraints, triggers and security policy metadata and compares
them with the EF design-time model. Missing, extra or changed required objects
fail validation.

## String bounds and key widths

Issue #1314 bounds SQL Server key, index, timestamp and check columns while
leaving the self-hosted SQLite model and layout unchanged. The provider maps
identifier/tenant keys and computed key columns to `nvarchar(128)`,
`holder_kind`/`scope_kind` to `nvarchar(16)`, `DateTimeOffset` to
`nvarchar(33)` and `DateOnly` to `nvarchar(10)`, preserves existing explicit
lengths (including `storyforge_schema` metadata), and derives the remaining
string maximums from the existing check bounds or enum literals. It fails
model customization if a string column has no bounded policy. Schema
validation rejects any key whose actual catalog width exceeds the SQL Server
clustered 900-byte or nonclustered 1,700-byte limit. Fresh schema creation
emits zero key-length warnings; the calculated maximum widths are 512 bytes for
clustered keys and 1,088 bytes for nonclustered keys. The only remaining
`nvarchar(max)` columns are `template_instantiations.summary_json` and
`template_update_proposals.diff_summary_json`, both bounded to 20,000
characters by their original check constraint and explicit model maximum
length. See
[Organization SQL Server key widths and string bounds](organization-sqlserver-key-widths.md)
for the per-key and per-index calculated widths.

## Collation and case rules

The SQL Server provider applies explicit `Latin1_General_100_BIN2` collation
to Organization module character columns and computed key columns, and the
RLS predicate applies explicit `BIN2` comparisons. This preserves the
self-hosted SQLite `BINARY` case/accent behavior instead of relying on the
database default `Latin1_General_100_CI_AS_SC`. See the
[collation and case-rule audit](organization-sqlserver-collation-audit.md) for
the full identifier, hash, enum, trigger, index and trailing-space mapping.

## Proof tests

`OrganizationSqlServerTests` runs only when these environment variables are
set:

- `CRONUSFLOW_TEST_SQLSERVER_HOST`
- `CRONUSFLOW_TEST_SQLSERVER_PORT`
- `CRONUSFLOW_TEST_SQLSERVER_USERNAME`
- `CRONUSFLOW_TEST_SQLSERVER_PASSWORD`
- `CRONUSFLOW_TEST_SQLSERVER_DATABASE` (prefix for disposable databases)

The test scope creates and drops a random database. The `Organization SQL
Server schema` CI job runs these tests on a SQL Server 2022 service container,
fails if the TRX reports skipped or zero executed tests, and then runs the
Organization SQLite and architecture regression tests.

The local proof used a disposable SQL Server 2022 container. Role-access tests
provision real SQL logins for the owner/migration, tenant and platform roles.
They verify owner-role initialization and validation, tenant-role denial of
initialization, validation, role provisioning, schema metadata DML, DDL,
security policy changes and metadata visibility, tenant-role DML on own rows
with platform rows hidden, catalog grants and denials, and validation failures
when role permissions change. A managed RDS SQL Server proof remains a
separate external dependency in
[SaaS roadmap](saas-implementation-roadmap.md) Phase 9 and is not claimed by
this path.
