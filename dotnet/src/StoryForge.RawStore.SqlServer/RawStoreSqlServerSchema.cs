namespace StoryForge.RawStore.SqlServer;

/// <summary>
/// SQL Server schema for the first 10 raw-store issues: the 9 platform identity
/// tables and the 32 tenant tables from #1347 through #1352. All text is
/// explicit nvarchar with an explicit collation: BIN2 for every key, hash,
/// token, status and enum, and CI_AS_SC only for user_logins.login_name.
/// </summary>
internal static class RawStoreSqlServerSchema
{
    public const string PlatformModuleName = "raw-store-platform";
    public const string TenantModuleName = "raw-store-tenant";
    public const int SchemaVersion = 1;
    public const int IdentifierMaxLength = 128;
    public const string OwnerRoleName = "storyforge_rawstore_owner";
    public const string PlatformRoleName = "storyforge_raw_platform_app";
    public const string TenantRoleName = "storyforge_raw_tenant_app";
    public const string PredicateFunctionName = "fn_storyforge_raw_tenant_predicate";
    public const string SecurityPolicyName = "RawStoreTenantIsolationPolicy";
    public const string Bin2Collation = "Latin1_General_100_BIN2";
    public const string LoginNameCollation = "Latin1_General_100_CI_AS_SC";
    public const int MaxClusteredKeyBytes = 900;
    public const int MaxNonclusteredKeyBytes = 1700;

    public static readonly string[] PlatformTables =
    [
        "users",
        "user_logins",
        "owners",
        "user_preferences",
        "sessions",
        "api_tokens",
        "pairing_codes",
        "user_active_organizations",
        "organizations",
    ];

    public static readonly string[] TenantTables =
    [
        "projects",
        "project_milestones",
        "project_deliverable_targets",
        "project_subresource_idempotency",
        "project_uploads",
        "service_connections",
        "project_connection_grants",
        "project_connection_defaults",
        "role_assignments",
        "service_identities",
        "service_identity_tokens",
        "organization_invitations",
        "organization_agents",
        "organization_agent_revisions",
        "oauth_authorization_codes",
        "oauth_mcp_tokens",
        "mcp_delegations",
        "runs",
        "run_steps",
        "run_events",
        "run_leases",
        "run_feedback",
        "approvals",
        "approval_rounds",
        "run_artifacts",
        "project_artifacts",
        "project_artifact_edges",
        "artifact_decisions",
        "artifact_ratings",
        "artifact_revisions",
        "artifact_active_versions",
        "diagnostic_occurrences",
    ];

    public static readonly string[] PlatformAppTables = PlatformTables;

    public static readonly string[] TenantAppTables = TenantTables;

    public static readonly string[] PlatformStatements = BuildPlatformStatements();

    public static readonly string[] TenantStatements = BuildTenantStatements();

    public static readonly string PredicateFunctionSql = $"""
        CREATE OR ALTER FUNCTION dbo.{PredicateFunctionName}
            (@organization_id nvarchar(128))
        RETURNS TABLE
        WITH SCHEMABINDING
        AS
        RETURN (
            SELECT 1 AS [allowed]
            WHERE @organization_id IS NOT NULL
              AND @organization_id COLLATE {Bin2Collation} <> N''
              AND @organization_id COLLATE {Bin2Collation}
                  = CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128))
        );
        """;

    public static readonly string DropSecurityPolicySql = $"""
        IF OBJECT_ID(N'dbo.{SecurityPolicyName}', N'SP') IS NOT NULL
            DROP SECURITY POLICY dbo.{SecurityPolicyName};
        """;

    public static string BuildSecurityPolicySql()
    {
        var parts = new List<string>();
        foreach (var table in TenantTables)
        {
            parts.Add($"ADD FILTER PREDICATE dbo.{PredicateFunctionName}(organization_id) ON dbo.{table}");
            parts.Add($"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}(organization_id) ON dbo.{table} AFTER INSERT");
            parts.Add($"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}(organization_id) ON dbo.{table} AFTER UPDATE");
        }

        return $"""
            CREATE SECURITY POLICY dbo.{SecurityPolicyName}
                {string.Join(",\n    ", parts)}
            WITH (STATE = ON);
            """;
    }

    private static string[] BuildPlatformStatements()
    {
        var statements = new List<string>
        {
            """
            CREATE TABLE dbo.users (
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                display_name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                disabled_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_users PRIMARY KEY (user_id)
            );
            """,
            """
            CREATE TABLE dbo.user_logins (
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                login_name nvarchar(256) COLLATE Latin1_General_100_CI_AS_SC NOT NULL,
                salt nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                hash nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_user_logins PRIMARY KEY (user_id),
                CONSTRAINT CK_user_logins_login_name_trimmed CHECK (
                    DATALENGTH(login_name) = DATALENGTH(LTRIM(RTRIM(login_name)))
                    AND LEN(login_name) > 0),
                CONSTRAINT UQ_user_logins_login_name UNIQUE (login_name)
            );
            """,
            """
            CREATE TABLE dbo.owners (
                id int NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                salt nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                hash nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_owners PRIMARY KEY (id),
                CONSTRAINT CK_owners_single CHECK (id = 1)
            );
            """,
            """
            CREATE TABLE dbo.user_preferences (
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                preferences_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_user_preferences PRIMARY KEY (user_id)
            );
            """,
            """
            CREATE TABLE dbo.sessions (
                id_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                actor nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                csrf_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                kind nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_sessions PRIMARY KEY (id_hash)
            );
            """,
            """
            CREATE TABLE dbo.api_tokens (
                token_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                prefix nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                hash nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                last_used_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_api_tokens PRIMARY KEY (token_id),
                CONSTRAINT UQ_api_tokens_hash UNIQUE (hash)
            );
            """,
            """
            CREATE TABLE dbo.pairing_codes (
                code_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                device_name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                used_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_pairing_codes PRIMARY KEY (code_hash)
            );
            """,
            """
            CREATE TABLE dbo.user_active_organizations (
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_user_active_organizations PRIMARY KEY (user_id)
            );
            """,
            """
            CREATE TABLE dbo.organizations (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                description nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                parent_organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                owner_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_organizations PRIMARY KEY (organization_id)
            );
            """,
            """
            CREATE INDEX IX_organizations_parent
                ON dbo.organizations (parent_organization_id);
            """,
        };
        return [.. statements];
    }

    private static string[] BuildTenantStatements()
    {
        var statements = new List<string>
        {
            """
            CREATE TABLE dbo.projects (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                description nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                settings_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                root_directory nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                owner_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_projects PRIMARY KEY (project_id),
                CONSTRAINT UQ_projects_org_project UNIQUE (organization_id, project_id)
            );
            """,
            """
            CREATE TABLE dbo.project_milestones (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                milestone_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                title nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                description nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                due_date nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                time_zone nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                completed_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                version int NOT NULL CONSTRAINT DF_project_milestones_version DEFAULT (1),
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_project_milestones PRIMARY KEY (milestone_id),
                CONSTRAINT CK_project_milestones_status CHECK (status IN ('open', 'completed', 'cancelled')),
                CONSTRAINT CK_project_milestones_version CHECK (version > 0),
                CONSTRAINT FK_project_milestones_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE INDEX IX_project_milestones_project_due
                ON dbo.project_milestones (organization_id, project_id, status, due_date, milestone_id);
            """,
            """
            CREATE TABLE dbo.project_deliverable_targets (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                deliverable_target_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                workflow_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                workflow_version nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                output_name nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                target_date nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                time_zone nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                version int NOT NULL CONSTRAINT DF_project_deliverable_targets_version DEFAULT (1),
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_project_deliverable_targets PRIMARY KEY (deliverable_target_id),
                CONSTRAINT CK_project_deliverable_targets_version CHECK (version > 0),
                CONSTRAINT UQ_project_deliverable_targets_identity UNIQUE
                    (project_id, workflow_id, workflow_version, output_name),
                CONSTRAINT FK_project_deliverable_targets_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE INDEX IX_project_deliverable_targets_project_due
                ON dbo.project_deliverable_targets (organization_id, project_id, target_date, deliverable_target_id);
            """,
            """
            CREATE TABLE dbo.project_subresource_idempotency (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                actor_user_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                route_key nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                idempotency_key nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                request_fingerprint nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                response_status int NOT NULL,
                resource_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                resource_version int NULL,
                response_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                idempotency_row_id bigint IDENTITY(1,1) NOT NULL,
                key_version int NOT NULL CONSTRAINT DF_project_subresource_idempotency_key_version DEFAULT (1),
                key_hash binary(32) NOT NULL,
                CONSTRAINT PK_project_subresource_idempotency PRIMARY KEY (idempotency_row_id),
                CONSTRAINT CK_project_subresource_idempotency_key_version CHECK (key_version > 0),
                CONSTRAINT FK_project_subresource_idempotency_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_project_subresource_idempotency_key
                ON dbo.project_subresource_idempotency (organization_id, key_version, key_hash);
            """,
            """
            CREATE INDEX IX_project_subresource_idempotency_expiry
                ON dbo.project_subresource_idempotency (organization_id, expires_at);
            """,
            """
            CREATE TABLE dbo.project_uploads (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                file_name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                media_type nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                byte_length bigint NOT NULL,
                relative_path nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                upload_row_id bigint IDENTITY(1,1) NOT NULL,
                CONSTRAINT PK_project_uploads PRIMARY KEY (upload_row_id),
                CONSTRAINT FK_project_uploads_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_project_uploads_identity
                ON dbo.project_uploads (organization_id, project_id, artifact_id);
            """,
            """
            CREATE TABLE dbo.service_connections (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                connection_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                owner_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                service_kind nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                label nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                account_label nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                auth_scheme nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                public_config_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                secret_ref nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                verified_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                verification_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_service_connections PRIMARY KEY (connection_id),
                CONSTRAINT UQ_service_connections_org_secret_ref UNIQUE (organization_id, secret_ref),
                CONSTRAINT UQ_service_connections_org_connection UNIQUE (organization_id, connection_id)
            );
            """,
            """
            CREATE TABLE dbo.project_connection_grants (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                grant_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                connection_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                service_kind nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                operations_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                granted_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_project_connection_grants PRIMARY KEY (grant_id),
                CONSTRAINT FK_project_connection_grants_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id),
                CONSTRAINT FK_project_connection_grants_connection FOREIGN KEY (organization_id, connection_id)
                    REFERENCES dbo.service_connections (organization_id, connection_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_project_connection_grants_active
                ON dbo.project_connection_grants (organization_id, project_id, connection_id)
                WHERE revoked_at IS NULL;
            """,
            """
            CREATE INDEX IX_project_connection_grants_project
                ON dbo.project_connection_grants (organization_id, project_id);
            """,
            """
            CREATE TABLE dbo.project_connection_defaults (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                service_kind nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                connection_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_project_connection_defaults PRIMARY KEY (organization_id, project_id, service_kind),
                CONSTRAINT FK_project_connection_defaults_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id),
                CONSTRAINT FK_project_connection_defaults_connection FOREIGN KEY (organization_id, connection_id)
                    REFERENCES dbo.service_connections (organization_id, connection_id)
            );
            """,
            """
            CREATE INDEX IX_project_connection_defaults_connection
                ON dbo.project_connection_defaults (organization_id, connection_id);
            """,
            """
            CREATE TABLE dbo.role_assignments (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                assignment_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scope_type nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scope_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                principal_type nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                principal_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                role_id nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                assigned_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_role_assignments PRIMARY KEY (assignment_id),
                CONSTRAINT CK_role_assignments_scope_type CHECK (scope_type IN ('organization', 'project')),
                CONSTRAINT CK_role_assignments_principal_type CHECK (principal_type IN ('user', 'service')),
                CONSTRAINT CK_role_assignments_role_id CHECK (role_id IN ('owner', 'administrator', 'manager', 'contributor', 'viewer'))
            );
            """,
            """
            CREATE UNIQUE INDEX UX_role_assignments_active
                ON dbo.role_assignments
                    (organization_id, scope_type, scope_id, principal_type, principal_id, role_id)
                WHERE revoked_at IS NULL;
            """,
            """
            CREATE INDEX IX_role_assignments_principal
                ON dbo.role_assignments (organization_id, principal_type, principal_id, revoked_at);
            """,
            """
            CREATE INDEX IX_role_assignments_organization
                ON dbo.role_assignments (organization_id, revoked_at);
            """,
            """
            CREATE TABLE dbo.service_identities (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                service_identity_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                description nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_service_identities PRIMARY KEY (service_identity_id),
                CONSTRAINT UQ_service_identities_org_identity UNIQUE (organization_id, service_identity_id)
            );
            """,
            """
            CREATE INDEX IX_service_identities_organization
                ON dbo.service_identities (organization_id, status);
            """,
            """
            CREATE TABLE dbo.service_identity_tokens (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                token_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                service_identity_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                prefix nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                hash nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                last_used_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_service_identity_tokens PRIMARY KEY (token_id),
                CONSTRAINT UQ_service_identity_tokens_org_hash UNIQUE (organization_id, hash),
                CONSTRAINT FK_service_identity_tokens_identity FOREIGN KEY (organization_id, service_identity_id)
                    REFERENCES dbo.service_identities (organization_id, service_identity_id)
            );
            """,
            """
            CREATE INDEX IX_service_identity_tokens_identity
                ON dbo.service_identity_tokens (organization_id, service_identity_id, revoked_at);
            """,
            """
            CREATE TABLE dbo.organization_invitations (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                invitation_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                invited_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                invited_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                roles_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                responded_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_organization_invitations PRIMARY KEY (invitation_id),
                CONSTRAINT CK_organization_invitations_status CHECK (status IN ('pending', 'accepted', 'rejected', 'revoked'))
            );
            """,
            """
            CREATE UNIQUE INDEX UX_organization_invitations_active
                ON dbo.organization_invitations (organization_id, invited_user_id)
                WHERE status = 'pending';
            """,
            """
            CREATE INDEX IX_organization_invitations_user
                ON dbo.organization_invitations (organization_id, invited_user_id, status);
            """,
            """
            CREATE TABLE dbo.organization_agents (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                agent_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                service_identity_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                current_instruction_revision int NOT NULL,
                CONSTRAINT PK_organization_agents PRIMARY KEY (agent_id),
                CONSTRAINT CK_organization_agents_revision CHECK (current_instruction_revision > 0),
                CONSTRAINT UQ_organization_agents_org_agent UNIQUE (organization_id, agent_id),
                CONSTRAINT UQ_organization_agents_identity UNIQUE (organization_id, service_identity_id),
                CONSTRAINT FK_organization_agents_identity FOREIGN KEY (organization_id, service_identity_id)
                    REFERENCES dbo.service_identities (organization_id, service_identity_id)
            );
            """,
            """
            CREATE TABLE dbo.organization_agent_revisions (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                agent_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revision int NOT NULL,
                instructions nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                instructions_sha256 nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_organization_agent_revisions PRIMARY KEY (organization_id, agent_id, revision),
                CONSTRAINT CK_organization_agent_revisions_revision CHECK (revision > 0),
                CONSTRAINT FK_organization_agent_revisions_agent FOREIGN KEY (organization_id, agent_id)
                    REFERENCES dbo.organization_agents (organization_id, agent_id)
            );
            """,
            """
            CREATE TABLE dbo.oauth_authorization_codes (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                code_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                client_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                redirect_uri nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                code_challenge nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                resource nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                used_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_oauth_authorization_codes PRIMARY KEY (code_hash)
            );
            """,
            """
            CREATE INDEX IX_oauth_authorization_codes_org_expires
                ON dbo.oauth_authorization_codes (organization_id, expires_at);
            """,
            """
            CREATE TABLE dbo.oauth_mcp_tokens (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                token_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                token_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                name nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                prefix nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                client_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                audience nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                last_used_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_oauth_mcp_tokens PRIMARY KEY (token_id),
                CONSTRAINT UQ_oauth_mcp_tokens_org_hash UNIQUE (organization_id, token_hash)
            );
            """,
            """
            CREATE INDEX IX_oauth_mcp_tokens_org_expires
                ON dbo.oauth_mcp_tokens (organization_id, expires_at);
            """,
            """
            CREATE TABLE dbo.mcp_delegations (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                delegation_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                delegation_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                mcp_token_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                actor nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                scopes nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                audience nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revoked_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_mcp_delegations PRIMARY KEY (delegation_id),
                CONSTRAINT UQ_mcp_delegations_org_hash UNIQUE (organization_id, delegation_hash)
            );
            """,
            """
            CREATE INDEX IX_mcp_delegations_org_expires
                ON dbo.mcp_delegations (organization_id, expires_at);
            """,
            """
            CREATE TABLE dbo.runs (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                workflow_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                workflow_version nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                package_path nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                provider nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                model nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                inputs_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                error nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                out_path nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                package_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                package_snapshot_path nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                connections_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                initiated_by_user_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                executing_service_identity_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                executing_agent_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                executing_agent_name nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                executing_agent_instruction_revision int NULL,
                executing_agent_instruction_sha256 nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                request_key nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_runs PRIMARY KEY (run_id),
                CONSTRAINT UQ_runs_org_run UNIQUE (organization_id, run_id),
                CONSTRAINT FK_runs_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_runs_org_request_key
                ON dbo.runs (organization_id, request_key)
                WHERE request_key IS NOT NULL;
            """,
            """
            CREATE INDEX IX_runs_org_created
                ON dbo.runs (organization_id, created_at DESC);
            """,
            """
            CREATE INDEX IX_runs_project_status
                ON dbo.runs (organization_id, project_id, status);
            """,
            """
            CREATE TABLE dbo.run_steps (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                attempt int NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                outputs_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                diagnostics_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                evaluation_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                provider nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                model nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                request_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                started_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                finished_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                service_kind nvarchar(64) COLLATE Latin1_General_100_BIN2 NULL,
                connection_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                operation nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_run_steps PRIMARY KEY (organization_id, run_id, step_id, attempt),
                CONSTRAINT FK_run_steps_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE TABLE dbo.run_events (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                sequence int NOT NULL,
                type nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                payload_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_run_events PRIMARY KEY (organization_id, run_id, sequence),
                CONSTRAINT FK_run_events_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE TABLE dbo.run_leases (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                owner_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                acquired_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                expires_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_run_leases PRIMARY KEY (organization_id, run_id),
                CONSTRAINT FK_run_leases_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE TABLE dbo.run_feedback (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                evaluation_step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                evaluation_attempt int NOT NULL,
                feedback_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_run_feedback PRIMARY KEY (organization_id, run_id, step_id),
                CONSTRAINT FK_run_feedback_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE TABLE dbo.approvals (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                round int NOT NULL CONSTRAINT DF_approvals_round DEFAULT (1),
                decision nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                actor nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                note nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                decided_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_approvals PRIMARY KEY (organization_id, run_id, step_id, round),
                CONSTRAINT FK_approvals_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE TABLE dbo.approval_rounds (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                approval_round_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                round int NOT NULL,
                opened_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                due_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                time_zone nvarchar(64) COLLATE Latin1_General_100_BIN2 NULL,
                closed_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_approval_rounds PRIMARY KEY (approval_round_id),
                CONSTRAINT CK_approval_rounds_round CHECK (round > 0),
                CONSTRAINT UQ_approval_rounds_run_step_round UNIQUE (organization_id, run_id, step_id, round),
                CONSTRAINT FK_approval_rounds_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE INDEX IX_approval_rounds_open_due
                ON dbo.approval_rounds (organization_id, closed_at, due_at, run_id);
            """,
            """
            CREATE TABLE dbo.run_artifacts (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                attempt int NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                media_type nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                relative_path nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                byte_length bigint NOT NULL,
                source nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                slot nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_run_artifacts_slot DEFAULT (N''),
                CONSTRAINT PK_run_artifacts PRIMARY KEY (organization_id, run_id, step_id, attempt, slot),
                CONSTRAINT FK_run_artifacts_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id),
                CONSTRAINT FK_run_artifacts_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE TABLE dbo.project_artifacts (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                artifact_row_id bigint IDENTITY(1,1) NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                version int NOT NULL,
                artifact_type nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                content_hash nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                attempt int NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                slot nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_project_artifacts_slot DEFAULT (N''),
                producer_kind nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_project_artifacts_producer_kind DEFAULT (N'workflow_step'),
                report_generation_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                media_type nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_project_artifacts_media_type DEFAULT (N'application/octet-stream'),
                byte_length bigint NOT NULL CONSTRAINT DF_project_artifacts_byte_length DEFAULT (0),
                relative_path nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_project_artifacts_relative_path DEFAULT (N''),
                file_name nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_project_artifacts PRIMARY KEY (artifact_row_id),
                CONSTRAINT CK_project_artifacts_producer_kind CHECK (producer_kind IN ('workflow_step', 'upload', 'report_generation')),
                CONSTRAINT CK_project_artifacts_report_generation CHECK (
                    (producer_kind <> 'report_generation' AND report_generation_id IS NULL)
                    OR (producer_kind = 'report_generation'
                        AND report_generation_id IS NOT NULL
                        AND LEN(report_generation_id) > 0
                        AND run_id IS NULL AND step_id IS NULL AND attempt IS NULL)),
                CONSTRAINT CK_project_artifacts_workflow_step CHECK (
                    producer_kind <> 'workflow_step'
                    OR (run_id IS NOT NULL AND step_id IS NOT NULL AND attempt IS NOT NULL)),
                CONSTRAINT FK_project_artifacts_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id),
                CONSTRAINT FK_project_artifacts_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_project_artifacts_owner_version
                ON dbo.project_artifacts (organization_id, project_id, artifact_id, version);
            """,
            """
            CREATE UNIQUE INDEX UX_project_artifacts_run_step_attempt_slot
                ON dbo.project_artifacts (organization_id, run_id, step_id, attempt, slot)
                WHERE run_id IS NOT NULL AND step_id IS NOT NULL AND attempt IS NOT NULL;
            """,
            """
            CREATE INDEX IX_project_artifacts_project_family
                ON dbo.project_artifacts (organization_id, project_id, artifact_id, version);
            """,
            """
            CREATE INDEX IX_project_artifacts_organization_family
                ON dbo.project_artifacts (organization_id, artifact_id, version);
            """,
            """
            CREATE TABLE dbo.project_artifact_edges (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                child_artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                child_version int NOT NULL,
                parent_artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                parent_version int NOT NULL,
                role nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                edge_row_id bigint IDENTITY(1,1) NOT NULL,
                CONSTRAINT PK_project_artifact_edges PRIMARY KEY (edge_row_id),
                CONSTRAINT UQ_project_artifact_edges_identity UNIQUE
                    (organization_id, project_id, child_artifact_id, child_version, parent_artifact_id, parent_version),
                CONSTRAINT FK_project_artifact_edges_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE TABLE dbo.artifact_decisions (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                version int NOT NULL,
                decision nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                comment nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                actor nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                decided_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                decision_row_id bigint IDENTITY(1,1) NOT NULL,
                CONSTRAINT PK_artifact_decisions PRIMARY KEY (decision_row_id),
                CONSTRAINT FK_artifact_decisions_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_artifact_decisions_identity
                ON dbo.artifact_decisions (organization_id, project_id, artifact_id, version);
            """,
            """
            CREATE TABLE dbo.artifact_ratings (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                rating_id bigint IDENTITY(1,1) NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                version int NOT NULL,
                score int NOT NULL,
                note nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                actor nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_artifact_ratings PRIMARY KEY (rating_id),
                CONSTRAINT FK_artifact_ratings_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE INDEX IX_artifact_ratings_family
                ON dbo.artifact_ratings (organization_id, project_id, artifact_id, version);
            """,
            """
            CREATE TABLE dbo.artifact_revisions (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                revision_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                source_version int NOT NULL,
                result_version int NOT NULL,
                instruction nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                actor nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                status nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                decided_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NULL,
                decided_by nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                previous_version int NULL,
                CONSTRAINT PK_artifact_revisions PRIMARY KEY (revision_id),
                CONSTRAINT FK_artifact_revisions_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE INDEX IX_artifact_revisions_family
                ON dbo.artifact_revisions (organization_id, project_id, artifact_id, created_at);
            """,
            """
            CREATE TABLE dbo.artifact_active_versions (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                artifact_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
                version int NOT NULL,
                updated_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                active_version_row_id bigint IDENTITY(1,1) NOT NULL,
                CONSTRAINT PK_artifact_active_versions PRIMARY KEY (active_version_row_id),
                CONSTRAINT FK_artifact_active_versions_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE UNIQUE INDEX UX_artifact_active_versions_identity
                ON dbo.artifact_active_versions (organization_id, project_id, artifact_id);
            """,
            """
            CREATE TABLE dbo.diagnostic_occurrences (
                organization_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                occurrence_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                created_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                severity nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                category nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                source_boundary nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                operation nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                code nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                message nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
                trace_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                request_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                parent_occurrence_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                run_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                step_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                attempt int NULL,
                project_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                workflow_id nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                workflow_version nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL,
                provider_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                model_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                integration_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                connection_id nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                retryable int NULL,
                fingerprint nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                fingerprint_version nvarchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
                details_json nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                exception_type nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL,
                CONSTRAINT PK_diagnostic_occurrences PRIMARY KEY (occurrence_id),
                CONSTRAINT CK_diagnostic_occurrences_retryable CHECK (retryable IS NULL OR retryable IN (0, 1)),
                CONSTRAINT FK_diagnostic_occurrences_run FOREIGN KEY (organization_id, run_id)
                    REFERENCES dbo.runs (organization_id, run_id),
                CONSTRAINT FK_diagnostic_occurrences_project FOREIGN KEY (organization_id, project_id)
                    REFERENCES dbo.projects (organization_id, project_id)
            );
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_created_at
                ON dbo.diagnostic_occurrences (organization_id, created_at);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_severity_created
                ON dbo.diagnostic_occurrences (organization_id, severity, created_at);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_category_created
                ON dbo.diagnostic_occurrences (organization_id, category, created_at);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_boundary_created
                ON dbo.diagnostic_occurrences (organization_id, source_boundary, created_at);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_run
                ON dbo.diagnostic_occurrences (organization_id, run_id);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_step
                ON dbo.diagnostic_occurrences (organization_id, step_id, attempt);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_workflow
                ON dbo.diagnostic_occurrences (organization_id, workflow_id, created_at);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_provider
                ON dbo.diagnostic_occurrences (organization_id, provider_id);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_integration
                ON dbo.diagnostic_occurrences (organization_id, integration_id);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_fingerprint
                ON dbo.diagnostic_occurrences (organization_id, fingerprint_version, fingerprint, created_at);
            """,
            """
            CREATE INDEX IX_diagnostic_occurrences_org_trace
                ON dbo.diagnostic_occurrences (organization_id, trace_id, created_at);
            """,
        };
        return [.. statements];
    }
}
