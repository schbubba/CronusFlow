# Organization SQL Server EF provider path

Issue #1313 adds an optional SQL Server EF Core schema path for the Organization
module. The default host and the SQLite/PostgreSQL paths do not reference the
new provider project.

## Provider path

- Project: `dotnet/src/StoryForge.Organization.Data.SqlServer` (not referenced by
  `StoryForge.App` or `StoryForge.Data`).
- Host configuration: `OrganizationSqlServerOptions` with host, port, database,
  username and password. Passwords and connection strings stay inside the
  provider assembly.
- Entry points: `OrganizationSqlServerModuleDatabase.InitializeAsync` creates or
  validates the module schema, and
  `OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync` validates it
  without changing it. Both are idempotent. `InitializeAsync` throws a
  `StoryForgeSchemaException` for invalid schema or lock failure;
  `ValidateCurrentSchemaAsync` returns a failed `StoryForgeSchemaValidation`
  result without changing the database.
- Initialization takes a session-scoped SQL Server application lock with
  `sp_getapplock` (`LockTimeoutMilliseconds = 10_000`). If the lock cannot be
  acquired, initialization fails with `schema_lock_busy` and creates no tables.

## Schema objects

The provider-neutral EF model stays in `StoryForge.Organization.Data`. The
optional provider's model customizer applies translated SQL Server check
expressions, computed columns and filtered/expression indexes without changing
the SQLite model. The optional provider adds 47 triggers, the schema-bound
tenant predicate function, and the `TenantIsolationPolicy` security policy.
Validation reads `sys.tables`, `sys.columns`, defaults, keys, indexes, foreign
keys, check constraints, triggers and security policy metadata and compares
them with the EF design-time model. Missing, extra or changed required objects
fail validation.

## Proof tests

`OrganizationSqlServerTests` runs only when these environment variables are
set:

- `STORYFORGE_TEST_SQLSERVER_HOST`
- `STORYFORGE_TEST_SQLSERVER_PORT`
- `STORYFORGE_TEST_SQLSERVER_USERNAME`
- `STORYFORGE_TEST_SQLSERVER_PASSWORD`
- `STORYFORGE_TEST_SQLSERVER_DATABASE` (prefix for disposable databases)

The test scope creates and drops a random database. The `Organization SQL
Server schema` CI job runs these tests on a SQL Server 2022 service container,
fails if the TRX reports skipped or zero executed tests, and then runs the
Organization SQLite and architecture regression tests.

The local proof used a disposable SQL Server 2022 container. A managed RDS SQL
Server proof remains a separate external dependency and is not claimed by this
path.
