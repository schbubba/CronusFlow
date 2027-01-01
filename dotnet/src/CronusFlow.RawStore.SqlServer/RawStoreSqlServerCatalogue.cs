namespace CronusFlow.RawStore.SqlServer;

/// <summary>
/// Single typed catalogue for the 47 hosted raw-store tables: columns, keys,
/// indexes, foreign keys, check constraints and key-width documentation.
/// The schema DDL, catalog validator and key-width document test all read from
/// this file; do not duplicate table or index rules elsewhere.
/// </summary>
internal enum RawStoreColumnStorage
{
    Nvarchar,
    NvarcharMax,
    Int,
    Bigint,
    Binary,
    Real,
}

internal enum RawStoreCollation
{
    Bin2,
    LoginName,
}

internal sealed record RawStoreColumnDefinition(
    string Name,
    RawStoreColumnStorage Storage,
    int Length,
    bool Nullable,
    RawStoreCollation Collation,
    bool Identity,
    string? DefaultName,
    string? DefaultExpression)
{
    public bool IsText => Storage is RawStoreColumnStorage.Nvarchar or RawStoreColumnStorage.NvarcharMax;

    public int MaxBytes => Storage switch
    {
        RawStoreColumnStorage.Nvarchar => Length * 2,
        RawStoreColumnStorage.NvarcharMax => -1,
        RawStoreColumnStorage.Int => 4,
        RawStoreColumnStorage.Bigint => 8,
        RawStoreColumnStorage.Binary => Length,
        RawStoreColumnStorage.Real => 4,
        _ => throw new InvalidOperationException($"Unsupported column storage for {Name}."),
    };

    public string SqlType => Storage switch
    {
        RawStoreColumnStorage.Nvarchar => $"nvarchar({Length})",
        RawStoreColumnStorage.NvarcharMax => "nvarchar(max)",
        RawStoreColumnStorage.Int => "int",
        RawStoreColumnStorage.Bigint => "bigint",
        RawStoreColumnStorage.Binary => $"binary({Length})",
        RawStoreColumnStorage.Real => "real",
        _ => throw new InvalidOperationException($"Unsupported column storage for {Name}."),
    };

    public string CollationSql => Collation switch
    {
        RawStoreCollation.Bin2 => "Latin1_General_100_BIN2",
        RawStoreCollation.LoginName => "Latin1_General_100_CI_AS_SC",
        _ => throw new InvalidOperationException($"Unsupported collation for {Name}."),
    };
}

internal enum RawStoreIndexKind
{
    PrimaryKey,
    UniqueConstraint,
    UniqueIndex,
    Index,
}

internal readonly record struct RawStoreIndexColumn(string Name, bool Descending = false)
{
    public static implicit operator RawStoreIndexColumn(string name) => new(name);
}

internal sealed record RawStoreIndexDefinition(
    string Name,
    RawStoreIndexKind Kind,
    RawStoreIndexColumn[] Columns,
    string? Filter = null)
{
    public bool IsUnique => Kind != RawStoreIndexKind.Index;

    public bool IsClustered => Kind == RawStoreIndexKind.PrimaryKey;

    public bool IsConstraint => Kind is RawStoreIndexKind.PrimaryKey or RawStoreIndexKind.UniqueConstraint;

    public string[] KeyColumns => Columns.Select(column => column.Name).ToArray();

    public string ColumnListSql => string.Join(", ", Columns.Select(column => column.Descending ? $"{column.Name} DESC" : column.Name));

    public string DocumentationColumns => "(" + string.Join(", ", Columns.Select(column => $"`{column.Name}`")) + ")";

    public int KeyBytes(RawStoreTableDefinition table) =>
        Columns.Sum(column => table.Column(column.Name).MaxBytes);
}

internal sealed record RawStoreForeignKeyDefinition(
    string Name,
    string[] Columns,
    string ReferenceTable,
    string[] ReferenceColumns);

internal sealed record RawStoreCheckDefinition(string Name, string Expression);

internal sealed record RawStoreTableDefinition(
    string Name,
    bool IsPlatform,
    string Slice,
    RawStoreColumnDefinition[] Columns,
    RawStoreIndexDefinition[] Indexes,
    RawStoreForeignKeyDefinition[] ForeignKeys,
    RawStoreCheckDefinition[] Checks)
{
    public const int ClusteredKeyLimitBytes = 900;
    public const int NonclusteredKeyLimitBytes = 1700;

    public RawStoreColumnDefinition Column(string name) =>
        Columns.SingleOrDefault(column => string.Equals(column.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Table {Name} has no column {name}.");

    public RawStoreIndexDefinition Index(string name) =>
        Indexes.SingleOrDefault(index => string.Equals(index.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Table {Name} has no index {name}.");

    public int MaxClusteredKeyBytes => Indexes
        .Where(index => index.IsClustered)
        .Select(index => index.KeyBytes(this))
        .DefaultIfEmpty(0)
        .Max();

    public int MaxNonclusteredKeyBytes => Indexes
        .Where(index => !index.IsClustered)
        .Select(index => index.KeyBytes(this))
        .DefaultIfEmpty(0)
        .Max();

    public RawStoreIndexDefinition WidestIndex => Indexes
        .OrderByDescending(index => index.KeyBytes(this))
        .First();

    public int MaxKeyBytes => WidestIndex.KeyBytes(this);

    public int MaxKeyLimit => WidestIndex.IsClustered ? ClusteredKeyLimitBytes : NonclusteredKeyLimitBytes;

    public string OrganizationKeyDocumentation
    {
        get
        {
            if (!IsPlatform)
            {
                return "Direct, non-null";
            }

            var organizationColumn = Columns.SingleOrDefault(column => column.Name == "organization_id");
            return organizationColumn is { Nullable: true }
                ? "Optional platform/user reference"
                : "Platform scope";
        }
    }

    public string KeySummaryDocumentation
    {
        get
        {
            var entries = new List<string>();
            var primaryKey = Indexes.Single(index => index.Kind == RawStoreIndexKind.PrimaryKey);
            entries.Add($"PK `{primaryKey.Name}` {primaryKey.DocumentationColumns} {primaryKey.KeyBytes(this)}");
            var uniqueKeys = Indexes
                .Where(index => index.Kind is RawStoreIndexKind.UniqueConstraint or RawStoreIndexKind.UniqueIndex)
                .ToArray();
            foreach (var unique in uniqueKeys)
            {
                var label = unique.Filter is null ? "UQ" : "filtered UQ";
                entries.Add($"{label} `{unique.Name}` {unique.DocumentationColumns} {unique.KeyBytes(this)}");
            }

            var listedMax = new[] { primaryKey }.Concat(uniqueKeys)
                .Select(index => index.KeyBytes(this))
                .DefaultIfEmpty(0)
                .Max();
            var widest = WidestIndex;
            if (widest.KeyBytes(this) > listedMax)
            {
                entries.Add($"max IX `{widest.Name}` {widest.DocumentationColumns} {widest.KeyBytes(this)}");
            }

            return string.Join("; ", entries);
        }
    }

    public string DocumentationRow(int number) =>
        $"| {number} | `{Name}` | {Slice} | {KeySummaryDocumentation} | {OrganizationKeyDocumentation} | {MaxKeyBytes} ({MaxKeyLimit}) |";
}

internal static class RawStoreSqlServerCatalogue
{
    public static readonly RawStoreTableDefinition[] PlatformTables =
    [
    Table(
        "users",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("user_id", 128),
            MaxText("display_name"),
            Text("status", 32),
            Text("created_at", 33),
            Text("disabled_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("users", "user_id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "user_logins",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("user_id", 128),
            Text("login_name", 256, collation: RawStoreCollation.LoginName),
            Text("salt", 256),
            Text("hash", 256),
            Text("created_at", 33),
            Text("updated_at", 33),
        ],
        indexes:
        [
            Pk("user_logins", "user_id"),
            Uq("UQ_user_logins_login_name", "login_name"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
            Ck("CK_user_logins_login_name_trimmed", "DATALENGTH(login_name) = DATALENGTH(LTRIM(RTRIM(login_name))) AND LEN(login_name) > 0"),
        ]),
    Table(
        "owners",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Int("id"),
            MaxText("name"),
            Text("salt", 256),
            Text("hash", 256),
            Text("created_at", 33),
            Text("user_id", 128, nullable: true),
        ],
        indexes:
        [
            Pk("owners", "id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
            Ck("CK_owners_single", "id = 1"),
        ]),
    Table(
        "user_preferences",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("user_id", 128),
            MaxText("preferences_json"),
            Text("updated_at", 33),
        ],
        indexes:
        [
            Pk("user_preferences", "user_id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "sessions",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("id_hash", 128),
            Text("actor", 128),
            MaxText("scopes"),
            Text("csrf_hash", 128, nullable: true),
            Text("kind", 32),
            Text("created_at", 33),
            Text("expires_at", 33),
            Text("revoked_at", 33, nullable: true),
            Text("user_id", 128, nullable: true),
            Text("organization_id", 128, nullable: true),
        ],
        indexes:
        [
            Pk("sessions", "id_hash"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "api_tokens",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("token_id", 128),
            MaxText("name"),
            Text("prefix", 64),
            Text("hash", 256),
            MaxText("scopes"),
            Text("created_at", 33),
            Text("expires_at", 33, nullable: true),
            Text("last_used_at", 33, nullable: true),
            Text("revoked_at", 33, nullable: true),
            Text("user_id", 128, nullable: true),
            Text("organization_id", 128, nullable: true),
        ],
        indexes:
        [
            Pk("api_tokens", "token_id"),
            Uq("UQ_api_tokens_hash", "hash"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "pairing_codes",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("code_hash", 128),
            MaxText("scopes"),
            MaxText("device_name"),
            Text("created_at", 33),
            Text("expires_at", 33),
            Text("used_at", 33, nullable: true),
            Text("user_id", 128, nullable: true),
            Text("organization_id", 128, nullable: true),
        ],
        indexes:
        [
            Pk("pairing_codes", "code_hash"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "user_active_organizations",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("user_id", 128),
            Text("organization_id", 128),
            Text("updated_at", 33),
        ],
        indexes:
        [
            Pk("user_active_organizations", "user_id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "organizations",
        platform: true,
        slice: "Platform #1347",
        columns:
        [
            Text("organization_id", 128),
            MaxText("name"),
            MaxText("description", nullable: true),
            Text("parent_organization_id", 128, nullable: true),
            Text("owner_user_id", 128),
            Text("status", 32),
            Text("created_at", 33),
            Text("updated_at", 33),
        ],
        indexes:
        [
            Pk("organizations", "organization_id"),
            Ix("IX_organizations_parent", "parent_organization_id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    ];

    public static readonly RawStoreTableDefinition[] TenantTables =
    [
    Table(
        "projects",
        platform: false,
        slice: "Tenant #1350",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            MaxText("name"),
            MaxText("description", nullable: true),
            Text("status", 32),
            MaxText("settings_json"),
            MaxText("root_directory"),
            Text("created_at", 33),
            Text("updated_at", 33),
            Text("owner_user_id", 128, nullable: true),
        ],
        indexes:
        [
            Pk("projects", "project_id"),
            Uq("UQ_projects_org_project", "organization_id", "project_id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "project_milestones",
        platform: false,
        slice: "Tenant #1350",
        columns:
        [
            Text("organization_id", 128),
            Text("milestone_id", 200),
            Text("project_id", 200),
            MaxText("title"),
            MaxText("description", nullable: true),
            Text("due_date", 33),
            Text("time_zone", 64),
            Text("status", 32),
            Text("completed_at", 33, nullable: true),
            Int("version", defaultName: "DF_project_milestones_version", defaultExpression: "1"),
            Text("created_at", 33),
            Text("updated_at", 33),
        ],
        indexes:
        [
            Pk("project_milestones", "milestone_id"),
            Ix("IX_project_milestones_project_due", "organization_id", "project_id", "status", "due_date", "milestone_id"),
        ],
        foreignKeys:
        [
            Fk("FK_project_milestones_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
            Ck("CK_project_milestones_status", "status IN ('open', 'completed', 'cancelled')"),
            Ck("CK_project_milestones_version", "version > 0"),
        ]),
    Table(
        "project_deliverable_targets",
        platform: false,
        slice: "Tenant #1350",
        columns:
        [
            Text("organization_id", 128),
            Text("deliverable_target_id", 200),
            Text("project_id", 200),
            Text("workflow_id", 200),
            Text("workflow_version", 200),
            Text("output_name", 200),
            Text("target_date", 33),
            Text("time_zone", 64),
            Int("version", defaultName: "DF_project_deliverable_targets_version", defaultExpression: "1"),
            Text("created_at", 33),
            Text("updated_at", 33),
        ],
        indexes:
        [
            Pk("project_deliverable_targets", "deliverable_target_id"),
            Uq("UQ_project_deliverable_targets_identity", "project_id", "workflow_id", "workflow_version", "output_name"),
            Ix("IX_project_deliverable_targets_project_due", "organization_id", "project_id", "target_date", "deliverable_target_id"),
        ],
        foreignKeys:
        [
            Fk("FK_project_deliverable_targets_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
            Ck("CK_project_deliverable_targets_version", "version > 0"),
        ]),
    Table(
        "project_subresource_idempotency",
        platform: false,
        slice: "Tenant #1350",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            Text("actor_user_id", 200),
            Text("route_key", 200),
            Text("idempotency_key", 200),
            Text("request_fingerprint", 128),
            Int("response_status"),
            Text("resource_id", 200, nullable: true),
            Int("resource_version", nullable: true),
            MaxText("response_json", nullable: true),
            Text("created_at", 33),
            Text("expires_at", 33),
            BigInt("idempotency_row_id", identity: true),
            Int("key_version", defaultName: "DF_project_subresource_idempotency_key_version", defaultExpression: "1"),
            Binary32("key_hash"),
        ],
        indexes:
        [
            Pk("project_subresource_idempotency", "idempotency_row_id"),
            Ux("UX_project_subresource_idempotency_key", ["organization_id", "key_version", "key_hash"]),
            Ix("IX_project_subresource_idempotency_expiry", "organization_id", "expires_at"),
        ],
        foreignKeys:
        [
            Fk("FK_project_subresource_idempotency_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
            Ck("CK_project_subresource_idempotency_key_version", "key_version > 0"),
        ]),
    Table(
        "project_uploads",
        platform: false,
        slice: "Tenant #1350",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            Text("artifact_id", 200),
            MaxText("file_name"),
            Text("media_type", 128),
            BigInt("byte_length"),
            MaxText("relative_path"),
            Text("created_at", 33),
            BigInt("upload_row_id", identity: true),
        ],
        indexes:
        [
            Pk("project_uploads", "upload_row_id"),
            Ux("UX_project_uploads_identity", ["organization_id", "project_id", "artifact_id"]),
        ],
        foreignKeys:
        [
            Fk("FK_project_uploads_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "service_connections",
        platform: false,
        slice: "Tenant #1349",
        columns:
        [
            Text("organization_id", 128),
            Text("connection_id", 128),
            Text("owner_user_id", 128, nullable: true),
            Text("service_kind", 64),
            MaxText("label"),
            MaxText("account_label", nullable: true),
            Text("auth_scheme", 64),
            MaxText("public_config_json"),
            Text("secret_ref", 256),
            Text("status", 32),
            Text("created_at", 33),
            Text("updated_at", 33),
            Text("verified_at", 33, nullable: true),
            MaxText("verification_json", nullable: true),
        ],
        indexes:
        [
            Pk("service_connections", "connection_id"),
            Uq("UQ_service_connections_org_secret_ref", "organization_id", "secret_ref"),
            Uq("UQ_service_connections_org_connection", "organization_id", "connection_id"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "project_connection_grants",
        platform: false,
        slice: "Tenant #1349",
        columns:
        [
            Text("organization_id", 128),
            Text("grant_id", 128),
            Text("project_id", 200),
            Text("connection_id", 128),
            Text("service_kind", 64),
            MaxText("operations_json"),
            Text("granted_by_user_id", 128),
            Text("created_at", 33),
            Text("revoked_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("project_connection_grants", "grant_id"),
            Ux("UX_project_connection_grants_active", ["organization_id", "project_id", "connection_id"], filter: "revoked_at IS NULL"),
            Ix("IX_project_connection_grants_project", "organization_id", "project_id"),
        ],
        foreignKeys:
        [
            Fk("FK_project_connection_grants_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
            Fk("FK_project_connection_grants_connection", ["organization_id", "connection_id"], "service_connections", ["organization_id", "connection_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "project_connection_defaults",
        platform: false,
        slice: "Tenant #1349",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            Text("service_kind", 64),
            Text("connection_id", 128),
        ],
        indexes:
        [
            Pk("project_connection_defaults", "organization_id", "project_id", "service_kind"),
            Ix("IX_project_connection_defaults_connection", "organization_id", "connection_id"),
        ],
        foreignKeys:
        [
            Fk("FK_project_connection_defaults_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
            Fk("FK_project_connection_defaults_connection", ["organization_id", "connection_id"], "service_connections", ["organization_id", "connection_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "role_assignments",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("assignment_id", 128),
            Text("scope_type", 32),
            Text("scope_id", 128),
            Text("principal_type", 32),
            Text("principal_id", 128),
            Text("role_id", 32),
            Text("assigned_by_user_id", 128, nullable: true),
            Text("created_at", 33),
            Text("revoked_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("role_assignments", "assignment_id"),
            Ux("UX_role_assignments_active", ["organization_id", "scope_type", "scope_id", "principal_type", "principal_id", "role_id"], filter: "revoked_at IS NULL"),
            Ix("IX_role_assignments_principal", "organization_id", "principal_type", "principal_id", "revoked_at"),
            Ix("IX_role_assignments_organization", "organization_id", "revoked_at"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
            Ck("CK_role_assignments_scope_type", "scope_type IN ('organization', 'project')"),
            Ck("CK_role_assignments_principal_type", "principal_type IN ('user', 'service')"),
            Ck("CK_role_assignments_role_id", "role_id IN ('owner', 'administrator', 'manager', 'contributor', 'viewer')"),
        ]),
    Table(
        "service_identities",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("service_identity_id", 128),
            MaxText("name"),
            MaxText("description", nullable: true),
            Text("status", 32),
            Text("created_by_user_id", 128, nullable: true),
            Text("created_at", 33),
            Text("updated_at", 33),
            Text("revoked_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("service_identities", "service_identity_id"),
            Uq("UQ_service_identities_org_identity", "organization_id", "service_identity_id"),
            Ix("IX_service_identities_organization", "organization_id", "status"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "service_identity_tokens",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("token_id", 128),
            Text("service_identity_id", 128),
            MaxText("name"),
            Text("prefix", 64),
            Text("hash", 256),
            MaxText("scopes"),
            Text("created_by_user_id", 128, nullable: true),
            Text("created_at", 33),
            Text("expires_at", 33, nullable: true),
            Text("last_used_at", 33, nullable: true),
            Text("revoked_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("service_identity_tokens", "token_id"),
            Uq("UQ_service_identity_tokens_org_hash", "organization_id", "hash"),
            Ix("IX_service_identity_tokens_identity", "organization_id", "service_identity_id", "revoked_at"),
        ],
        foreignKeys:
        [
            Fk("FK_service_identity_tokens_identity", ["organization_id", "service_identity_id"], "service_identities", ["organization_id", "service_identity_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "organization_invitations",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("invitation_id", 128),
            Text("invited_user_id", 128),
            Text("invited_by_user_id", 128, nullable: true),
            MaxText("roles_json"),
            Text("status", 32),
            Text("created_at", 33),
            Text("updated_at", 33),
            Text("responded_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("organization_invitations", "invitation_id"),
            Ux("UX_organization_invitations_active", ["organization_id", "invited_user_id"], filter: "status = 'pending'"),
            Ix("IX_organization_invitations_user", "organization_id", "invited_user_id", "status"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
            Ck("CK_organization_invitations_status", "status IN ('pending', 'accepted', 'rejected', 'revoked')"),
        ]),
    Table(
        "organization_agents",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("agent_id", 128),
            Text("service_identity_id", 128),
            Int("current_instruction_revision"),
        ],
        indexes:
        [
            Pk("organization_agents", "agent_id"),
            Uq("UQ_organization_agents_org_agent", "organization_id", "agent_id"),
            Uq("UQ_organization_agents_identity", "organization_id", "service_identity_id"),
        ],
        foreignKeys:
        [
            Fk("FK_organization_agents_identity", ["organization_id", "service_identity_id"], "service_identities", ["organization_id", "service_identity_id"]),
        ],
        checks:
        [
            Ck("CK_organization_agents_revision", "current_instruction_revision > 0"),
        ]),
    Table(
        "organization_agent_revisions",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("agent_id", 128),
            Int("revision"),
            MaxText("instructions"),
            Text("instructions_sha256", 128),
            Text("created_by_user_id", 128, nullable: true),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("organization_agent_revisions", "organization_id", "agent_id", "revision"),
        ],
        foreignKeys:
        [
            Fk("FK_organization_agent_revisions_agent", ["organization_id", "agent_id"], "organization_agents", ["organization_id", "agent_id"]),
        ],
        checks:
        [
            Ck("CK_organization_agent_revisions_revision", "revision > 0"),
        ]),
    Table(
        "oauth_authorization_codes",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("code_hash", 128),
            Text("client_id", 128),
            MaxText("redirect_uri"),
            Text("user_id", 128),
            MaxText("scopes"),
            Text("code_challenge", 256),
            MaxText("resource"),
            Text("created_at", 33),
            Text("expires_at", 33),
            Text("used_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("oauth_authorization_codes", "code_hash"),
            Ix("IX_oauth_authorization_codes_org_expires", "organization_id", "expires_at"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "oauth_mcp_tokens",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("token_id", 128),
            Text("token_hash", 128),
            MaxText("name"),
            Text("prefix", 64),
            Text("client_id", 128),
            Text("user_id", 128),
            MaxText("scopes"),
            MaxText("audience"),
            Text("created_at", 33),
            Text("expires_at", 33),
            Text("last_used_at", 33, nullable: true),
            Text("revoked_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("oauth_mcp_tokens", "token_id"),
            Uq("UQ_oauth_mcp_tokens_org_hash", "organization_id", "token_hash"),
            Ix("IX_oauth_mcp_tokens_org_expires", "organization_id", "expires_at"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "mcp_delegations",
        platform: false,
        slice: "Tenant #1348",
        columns:
        [
            Text("organization_id", 128),
            Text("delegation_id", 128),
            Text("delegation_hash", 128),
            Text("mcp_token_id", 128),
            Text("actor", 128),
            Text("user_id", 128),
            MaxText("scopes"),
            MaxText("audience"),
            Text("created_at", 33),
            Text("expires_at", 33),
            Text("revoked_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("mcp_delegations", "delegation_id"),
            Uq("UQ_mcp_delegations_org_hash", "organization_id", "delegation_hash"),
            Ix("IX_mcp_delegations_org_expires", "organization_id", "expires_at"),
        ],
        foreignKeys:
        [
        ],
        checks:
        [
        ]),
    Table(
        "runs",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Text("workflow_id", 200),
            Text("workflow_version", 200),
            MaxText("package_path"),
            Text("status", 32),
            Text("provider", 128, nullable: true),
            Text("model", 128, nullable: true),
            MaxText("inputs_json"),
            MaxText("error", nullable: true),
            Text("created_at", 33),
            Text("updated_at", 33),
            MaxText("out_path", nullable: true),
            Text("project_id", 200, nullable: true),
            Text("package_hash", 128, nullable: true),
            MaxText("package_snapshot_path", nullable: true),
            MaxText("connections_json", nullable: true),
            Text("initiated_by_user_id", 128, nullable: true),
            Text("executing_service_identity_id", 128, nullable: true),
            Text("executing_agent_id", 128, nullable: true),
            MaxText("executing_agent_name", nullable: true),
            Int("executing_agent_instruction_revision", nullable: true),
            Text("executing_agent_instruction_sha256", 128, nullable: true),
            Text("request_key", 128, nullable: true),
        ],
        indexes:
        [
            Pk("runs", "run_id"),
            Uq("UQ_runs_org_run", "organization_id", "run_id"),
            Ux("UX_runs_org_request_key", ["organization_id", "request_key"], filter: "request_key IS NOT NULL"),
            Ix("IX_runs_org_created", "organization_id", Desc("created_at")),
            Ix("IX_runs_project_status", "organization_id", "project_id", "status"),
        ],
        foreignKeys:
        [
            Fk("FK_runs_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "run_steps",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Text("step_id", 128),
            Int("attempt"),
            Text("status", 32),
            MaxText("outputs_json", nullable: true),
            MaxText("diagnostics_json", nullable: true),
            MaxText("evaluation_json", nullable: true),
            Text("provider", 128, nullable: true),
            Text("model", 128, nullable: true),
            Text("request_id", 128, nullable: true),
            Text("started_at", 33, nullable: true),
            Text("finished_at", 33, nullable: true),
            Text("service_kind", 64, nullable: true),
            Text("connection_id", 128, nullable: true),
            Text("operation", 128, nullable: true),
        ],
        indexes:
        [
            Pk("run_steps", "organization_id", "run_id", "step_id", "attempt"),
        ],
        foreignKeys:
        [
            Fk("FK_run_steps_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "run_events",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Int("sequence"),
            Text("type", 128),
            MaxText("payload_json"),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("run_events", "organization_id", "run_id", "sequence"),
        ],
        foreignKeys:
        [
            Fk("FK_run_events_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "run_leases",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Text("owner_id", 128),
            Text("acquired_at", 33),
            Text("expires_at", 33),
        ],
        indexes:
        [
            Pk("run_leases", "organization_id", "run_id"),
        ],
        foreignKeys:
        [
            Fk("FK_run_leases_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "run_feedback",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Text("step_id", 128),
            Text("evaluation_step_id", 128),
            Int("evaluation_attempt"),
            MaxText("feedback_json"),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("run_feedback", "organization_id", "run_id", "step_id"),
        ],
        foreignKeys:
        [
            Fk("FK_run_feedback_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "approvals",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Text("step_id", 128),
            Int("round", defaultName: "DF_approvals_round", defaultExpression: "1"),
            Text("decision", 32),
            Text("actor", 128),
            MaxText("note", nullable: true),
            Text("decided_at", 33),
        ],
        indexes:
        [
            Pk("approvals", "organization_id", "run_id", "step_id", "round"),
        ],
        foreignKeys:
        [
            Fk("FK_approvals_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "approval_rounds",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("approval_round_id", 128),
            Text("run_id", 128),
            Text("step_id", 128),
            Int("round"),
            Text("opened_at", 33),
            Text("due_at", 33, nullable: true),
            Text("time_zone", 64, nullable: true),
            Text("closed_at", 33, nullable: true),
        ],
        indexes:
        [
            Pk("approval_rounds", "approval_round_id"),
            Uq("UQ_approval_rounds_run_step_round", "organization_id", "run_id", "step_id", "round"),
            Ix("IX_approval_rounds_open_due", "organization_id", "closed_at", "due_at", "run_id"),
        ],
        foreignKeys:
        [
            Fk("FK_approval_rounds_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
            Ck("CK_approval_rounds_round", "round > 0"),
        ]),
    Table(
        "run_artifacts",
        platform: false,
        slice: "Tenant #1351",
        columns:
        [
            Text("organization_id", 128),
            Text("run_id", 128),
            Text("step_id", 128),
            Int("attempt"),
            Text("artifact_id", 200),
            Text("media_type", 128),
            MaxText("relative_path"),
            BigInt("byte_length"),
            Text("source", 64),
            Text("created_at", 33),
            Text("project_id", 200, nullable: true),
            Text("slot", 64, defaultName: "DF_run_artifacts_slot", defaultExpression: "N''"),
        ],
        indexes:
        [
            Pk("run_artifacts", "organization_id", "run_id", "step_id", "attempt", "slot"),
        ],
        foreignKeys:
        [
            Fk("FK_run_artifacts_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
            Fk("FK_run_artifacts_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "project_artifacts",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200, nullable: true),
            BigInt("artifact_row_id", identity: true),
            Text("artifact_id", 200),
            Int("version"),
            Text("artifact_type", 64),
            Text("status", 32),
            Text("content_hash", 128, nullable: true),
            Text("run_id", 128, nullable: true),
            Text("step_id", 128, nullable: true),
            Int("attempt", nullable: true),
            Text("created_at", 33),
            Text("slot", 64, defaultName: "DF_project_artifacts_slot", defaultExpression: "N''"),
            Text("producer_kind", 32, defaultName: "DF_project_artifacts_producer_kind", defaultExpression: "N'workflow_step'"),
            Text("report_generation_id", 128, nullable: true),
            Text("media_type", 128, defaultName: "DF_project_artifacts_media_type", defaultExpression: "N'application/octet-stream'"),
            BigInt("byte_length", defaultName: "DF_project_artifacts_byte_length", defaultExpression: "0"),
            MaxText("relative_path", defaultName: "DF_project_artifacts_relative_path", defaultExpression: "N''"),
            MaxText("file_name", nullable: true),
        ],
        indexes:
        [
            Pk("project_artifacts", "artifact_row_id"),
            Ux("UX_project_artifacts_owner_version", ["organization_id", "project_id", "artifact_id", "version"]),
            Ux("UX_project_artifacts_run_step_attempt_slot", ["organization_id", "run_id", "step_id", "attempt", "slot"], filter: "run_id IS NOT NULL AND step_id IS NOT NULL AND attempt IS NOT NULL"),
            Ix("IX_project_artifacts_project_family", "organization_id", "project_id", "artifact_id", "version"),
            Ix("IX_project_artifacts_organization_family", "organization_id", "artifact_id", "version"),
        ],
        foreignKeys:
        [
            Fk("FK_project_artifacts_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
            Fk("FK_project_artifacts_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
            Ck("CK_project_artifacts_producer_kind", "producer_kind IN ('workflow_step', 'upload', 'report_generation')"),
            Ck("CK_project_artifacts_report_generation", "(producer_kind <> 'report_generation' AND report_generation_id IS NULL) OR (producer_kind = 'report_generation' AND report_generation_id IS NOT NULL AND LEN(report_generation_id) > 0 AND run_id IS NULL AND step_id IS NULL AND attempt IS NULL)"),
            Ck("CK_project_artifacts_workflow_step", "producer_kind <> 'workflow_step' OR (run_id IS NOT NULL AND step_id IS NOT NULL AND attempt IS NOT NULL)"),
        ]),
    Table(
        "project_artifact_edges",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            Text("child_artifact_id", 200),
            Int("child_version"),
            Text("parent_artifact_id", 200),
            Int("parent_version"),
            Text("role", 64),
            BigInt("edge_row_id", identity: true),
        ],
        indexes:
        [
            Pk("project_artifact_edges", "edge_row_id"),
            Uq("UQ_project_artifact_edges_identity", "organization_id", "project_id", "child_artifact_id", "child_version", "parent_artifact_id", "parent_version"),
        ],
        foreignKeys:
        [
            Fk("FK_project_artifact_edges_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "artifact_decisions",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            Text("artifact_id", 200),
            Int("version"),
            Text("decision", 32),
            MaxText("comment", nullable: true),
            Text("actor", 128),
            Text("decided_at", 33),
            BigInt("decision_row_id", identity: true),
        ],
        indexes:
        [
            Pk("artifact_decisions", "decision_row_id"),
            Ux("UX_artifact_decisions_identity", ["organization_id", "project_id", "artifact_id", "version"]),
        ],
        foreignKeys:
        [
            Fk("FK_artifact_decisions_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "artifact_ratings",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            BigInt("rating_id", identity: true),
            Text("project_id", 200),
            Text("artifact_id", 200),
            Int("version"),
            Int("score"),
            MaxText("note", nullable: true),
            Text("actor", 128),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("artifact_ratings", "rating_id"),
            Ix("IX_artifact_ratings_family", "organization_id", "project_id", "artifact_id", "version"),
        ],
        foreignKeys:
        [
            Fk("FK_artifact_ratings_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "artifact_revisions",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            Text("revision_id", 128),
            Text("project_id", 200),
            Text("artifact_id", 200),
            Int("source_version"),
            Int("result_version"),
            MaxText("instruction"),
            Text("actor", 128),
            Text("status", 32),
            Text("created_at", 33),
            Text("decided_at", 33, nullable: true),
            Text("decided_by", 128, nullable: true),
            Int("previous_version", nullable: true),
        ],
        indexes:
        [
            Pk("artifact_revisions", "revision_id"),
            Ix("IX_artifact_revisions_family", "organization_id", "project_id", "artifact_id", "created_at"),
        ],
        foreignKeys:
        [
            Fk("FK_artifact_revisions_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "artifact_active_versions",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            Text("project_id", 200),
            Text("artifact_id", 200),
            Int("version"),
            Text("updated_at", 33),
            BigInt("active_version_row_id", identity: true),
        ],
        indexes:
        [
            Pk("artifact_active_versions", "active_version_row_id"),
            Ux("UX_artifact_active_versions_identity", ["organization_id", "project_id", "artifact_id"]),
        ],
        foreignKeys:
        [
            Fk("FK_artifact_active_versions_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "diagnostic_occurrences",
        platform: false,
        slice: "Tenant #1352",
        columns:
        [
            Text("organization_id", 128),
            Text("occurrence_id", 128),
            Text("created_at", 33),
            Text("severity", 32),
            Text("category", 64),
            Text("source_boundary", 64),
            Text("operation", 128),
            Text("code", 128),
            MaxText("message"),
            Text("trace_id", 128, nullable: true),
            Text("request_id", 128, nullable: true),
            Text("parent_occurrence_id", 128, nullable: true),
            Text("run_id", 128, nullable: true),
            Text("step_id", 128, nullable: true),
            Int("attempt", nullable: true),
            Text("project_id", 200, nullable: true),
            Text("workflow_id", 200, nullable: true),
            Text("workflow_version", 200, nullable: true),
            Text("provider_id", 128, nullable: true),
            Text("model_id", 128, nullable: true),
            Text("integration_id", 128, nullable: true),
            Text("connection_id", 128, nullable: true),
            Int("retryable", nullable: true),
            Text("fingerprint", 128),
            Text("fingerprint_version", 32),
            MaxText("details_json", nullable: true),
            MaxText("exception_type", nullable: true),
        ],
        indexes:
        [
            Pk("diagnostic_occurrences", "occurrence_id"),
            Ix("IX_diagnostic_occurrences_org_created_at", "organization_id", "created_at"),
            Ix("IX_diagnostic_occurrences_org_severity_created", "organization_id", "severity", "created_at"),
            Ix("IX_diagnostic_occurrences_org_category_created", "organization_id", "category", "created_at"),
            Ix("IX_diagnostic_occurrences_org_boundary_created", "organization_id", "source_boundary", "created_at"),
            Ix("IX_diagnostic_occurrences_org_run", "organization_id", "run_id"),
            Ix("IX_diagnostic_occurrences_org_step", "organization_id", "step_id", "attempt"),
            Ix("IX_diagnostic_occurrences_org_workflow", "organization_id", "workflow_id", "created_at"),
            Ix("IX_diagnostic_occurrences_org_provider", "organization_id", "provider_id"),
            Ix("IX_diagnostic_occurrences_org_integration", "organization_id", "integration_id"),
            Ix("IX_diagnostic_occurrences_org_fingerprint", "organization_id", "fingerprint_version", "fingerprint", "created_at"),
            Ix("IX_diagnostic_occurrences_org_trace", "organization_id", "trace_id", "created_at"),
        ],
        foreignKeys:
        [
            Fk("FK_diagnostic_occurrences_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
            Fk("FK_diagnostic_occurrences_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
            Ck("CK_diagnostic_occurrences_retryable", "retryable IS NULL OR retryable IN (0, 1)"),
        ]),
    Table(
        "qa_reports",
        platform: false,
        slice: "Tenant #1353",
        columns:
        [
            Text("organization_id", 128),
            Text("report_id", 128),
            Text("project_id", 200),
            MaxText("summary_json"),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("qa_reports", "report_id"),
            Uq("UQ_qa_reports_org_report", "organization_id", "report_id"),
        ],
        foreignKeys:
        [
            Fk("FK_qa_reports_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "qa_judgments",
        platform: false,
        slice: "Tenant #1353",
        columns:
        [
            Text("organization_id", 128),
            Text("judgment_id", 128),
            Text("project_id", 200),
            Text("model", 128),
            MaxText("result"),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("qa_judgments", "judgment_id"),
            Uq("UQ_qa_judgments_org_judgment", "organization_id", "judgment_id"),
        ],
        foreignKeys:
        [
            Fk("FK_qa_judgments_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "qa_calibrations",
        platform: false,
        slice: "Tenant #1353",
        columns:
        [
            Text("organization_id", 128),
            Text("calibration_id", 128),
            Text("project_id", 200),
            Real("value"),
            Text("actor", 128),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("qa_calibrations", "calibration_id"),
            Uq("UQ_qa_calibrations_org_calibration", "organization_id", "calibration_id"),
        ],
        foreignKeys:
        [
            Fk("FK_qa_calibrations_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "qa_reviews",
        platform: false,
        slice: "Tenant #1353",
        columns:
        [
            Text("organization_id", 128),
            Text("review_id", 128),
            Text("project_id", 200),
            Text("decision", 32),
            MaxText("note", nullable: true),
            Text("actor", 128),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("qa_reviews", "review_id"),
            Uq("UQ_qa_reviews_org_review", "organization_id", "review_id"),
        ],
        foreignKeys:
        [
            Fk("FK_qa_reviews_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "batches",
        platform: false,
        slice: "Tenant #1353",
        columns:
        [
            Text("organization_id", 128),
            Text("batch_id", 128),
            Text("project_id", 200),
            Text("workflow_id", 200),
            Text("workflow_version", 200),
            Text("created_at", 33),
        ],
        indexes:
        [
            Pk("batches", "batch_id"),
            Uq("UQ_batches_org_batch", "organization_id", "batch_id"),
        ],
        foreignKeys:
        [
            Fk("FK_batches_project", ["organization_id", "project_id"], "projects", ["organization_id", "project_id"]),
        ],
        checks:
        [
        ]),
    Table(
        "batch_runs",
        platform: false,
        slice: "Tenant #1353",
        columns:
        [
            Text("organization_id", 128),
            Text("batch_id", 128),
            Text("run_id", 128),
            Int("position"),
        ],
        indexes:
        [
            Pk("batch_runs", "organization_id", "batch_id", "run_id"),
        ],
        foreignKeys:
        [
            Fk("FK_batch_runs_batch", ["organization_id", "batch_id"], "batches", ["organization_id", "batch_id"]),
            Fk("FK_batch_runs_run", ["organization_id", "run_id"], "runs", ["organization_id", "run_id"]),
        ],
        checks:
        [
        ]),
    ];

    public static readonly RawStoreTableDefinition[] AllTables =
    [
        .. PlatformTables,
        .. TenantTables,
    ];

    public static void Validate()
    {
        var tableNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in AllTables)
        {
            ValidateIdentifier(table.Name, "table");
            if (!tableNames.Add(table.Name))
            {
                throw new InvalidOperationException($"Duplicate raw-store table {table.Name}.");
            }

            var columnNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var column in table.Columns)
            {
                ValidateIdentifier(column.Name, $"column in {table.Name}");
                if (!columnNames.Add(column.Name))
                {
                    throw new InvalidOperationException($"Duplicate column {table.Name}.{column.Name}.");
                }

                if (column.DefaultName is not null)
                {
                    ValidateIdentifier(column.DefaultName, $"default in {table.Name}");
                }

                if (column.IsText && column.Collation is not (RawStoreCollation.Bin2 or RawStoreCollation.LoginName))
                {
                    throw new InvalidOperationException($"Column {table.Name}.{column.Name} has an unknown collation.");
                }
            }

            var indexNames = new HashSet<string>(StringComparer.Ordinal);
            if (table.Indexes.Count(index => index.Kind == RawStoreIndexKind.PrimaryKey) != 1)
            {
                throw new InvalidOperationException($"Table {table.Name} must have exactly one primary key.");
            }

            foreach (var index in table.Indexes)
            {
                ValidateIdentifier(index.Name, $"index in {table.Name}");
                if (!indexNames.Add(index.Name))
                {
                    throw new InvalidOperationException($"Duplicate index {table.Name}.{index.Name}.");
                }

                foreach (var keyColumn in index.Columns)
                {
                    var column = table.Column(keyColumn.Name);
                    if (column.Storage == RawStoreColumnStorage.NvarcharMax)
                    {
                        throw new InvalidOperationException($"Index {table.Name}.{index.Name} uses nvarchar(max) key column {column.Name}.");
                    }
                }

                var width = index.KeyBytes(table);
                var limit = index.IsClustered
                    ? RawStoreTableDefinition.ClusteredKeyLimitBytes
                    : RawStoreTableDefinition.NonclusteredKeyLimitBytes;
                if (width > limit)
                {
                    throw new InvalidOperationException($"Index {table.Name}.{index.Name} key width {width} exceeds {limit} bytes.");
                }
            }

            foreach (var foreignKey in table.ForeignKeys)
            {
                ValidateIdentifier(foreignKey.Name, $"foreign key in {table.Name}");
                var target = AllTables.SingleOrDefault(candidate => candidate.Name == foreignKey.ReferenceTable)
                    ?? throw new InvalidOperationException($"Foreign key {table.Name}.{foreignKey.Name} references unknown table {foreignKey.ReferenceTable}.");
                if (target.IsPlatform != table.IsPlatform)
                {
                    throw new InvalidOperationException($"Foreign key {table.Name}.{foreignKey.Name} crosses the platform/tenant database boundary.");
                }

                if (foreignKey.Columns.Length != foreignKey.ReferenceColumns.Length)
                {
                    throw new InvalidOperationException($"Foreign key {table.Name}.{foreignKey.Name} has mismatched column counts.");
                }

                foreach (var column in foreignKey.Columns)
                {
                    _ = table.Column(column);
                }

                foreach (var column in foreignKey.ReferenceColumns)
                {
                    _ = target.Column(column);
                }
            }

            foreach (var check in table.Checks)
            {
                ValidateIdentifier(check.Name, $"check constraint in {table.Name}");
            }

            if (!table.IsPlatform)
            {
                var organization = table.Column("organization_id");
                if (organization.Nullable
                    || organization.Storage != RawStoreColumnStorage.Nvarchar
                    || organization.Length != 128
                    || organization.Collation != RawStoreCollation.Bin2)
                {
                    throw new InvalidOperationException($"Tenant table {table.Name} organization_id must be nvarchar(128) BIN2 NOT NULL.");
                }

                if (!table.Indexes.Any(index => index.Columns.Length > 0 && index.Columns[0].Name == "organization_id"))
                {
                    throw new InvalidOperationException($"Tenant table {table.Name} has no organization-leading index.");
                }
            }
        }

    }

    private static void ValidateIdentifier(string name, string kind)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128)
        {
            throw new InvalidOperationException($"Invalid raw-store {kind} identifier '{name}'.");
        }
    }

    public static RawStoreTableDefinition Find(string name) =>
        AllTables.SingleOrDefault(table => string.Equals(table.Name, name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Unknown raw-store table {name}.");

    private static RawStoreTableDefinition Table(
        string name,
        bool platform,
        string slice,
        RawStoreColumnDefinition[] columns,
        RawStoreIndexDefinition[] indexes,
        RawStoreForeignKeyDefinition[] foreignKeys,
        RawStoreCheckDefinition[] checks)
    {
        var table = new RawStoreTableDefinition(name, platform, slice, columns, indexes, foreignKeys, checks);
        foreach (var index in indexes)
        {
            foreach (var column in index.KeyColumns)
            {
                _ = table.Column(column);
            }
        }

        foreach (var foreignKey in foreignKeys)
        {
            foreach (var column in foreignKey.Columns)
            {
                _ = table.Column(column);
            }
        }

        return table;
    }

    private static RawStoreColumnDefinition Text(
        string name,
        int length,
        bool nullable = false,
        RawStoreCollation collation = RawStoreCollation.Bin2,
        string? defaultName = null,
        string? defaultExpression = null) =>
        new(name, RawStoreColumnStorage.Nvarchar, length, nullable, collation, false, defaultName, defaultExpression);

    private static RawStoreColumnDefinition MaxText(
        string name,
        bool nullable = false,
        string? defaultName = null,
        string? defaultExpression = null) =>
        new(name, RawStoreColumnStorage.NvarcharMax, 0, nullable, RawStoreCollation.Bin2, false, defaultName, defaultExpression);

    private static RawStoreColumnDefinition Int(
        string name,
        bool nullable = false,
        string? defaultName = null,
        string? defaultExpression = null) =>
        new(name, RawStoreColumnStorage.Int, 0, nullable, RawStoreCollation.Bin2, false, defaultName, defaultExpression);

    private static RawStoreColumnDefinition BigInt(
        string name,
        bool nullable = false,
        bool identity = false,
        string? defaultName = null,
        string? defaultExpression = null) =>
        new(name, RawStoreColumnStorage.Bigint, 0, nullable, RawStoreCollation.Bin2, identity, defaultName, defaultExpression);

    private static RawStoreColumnDefinition Binary32(string name, bool nullable = false) =>
        new(name, RawStoreColumnStorage.Binary, 32, nullable, RawStoreCollation.Bin2, false, null, null);

    private static RawStoreColumnDefinition Real(string name, bool nullable = false) =>
        new(name, RawStoreColumnStorage.Real, 0, nullable, RawStoreCollation.Bin2, false, null, null);

    private static RawStoreIndexDefinition Pk(string table, params RawStoreIndexColumn[] columns) =>
        new($"PK_{table}", RawStoreIndexKind.PrimaryKey, columns);

    private static RawStoreIndexDefinition Uq(string name, params RawStoreIndexColumn[] columns) =>
        new(name, RawStoreIndexKind.UniqueConstraint, columns);

    private static RawStoreIndexDefinition Ux(string name, RawStoreIndexColumn[] columns, string? filter = null) =>
        new(name, RawStoreIndexKind.UniqueIndex, columns, filter);

    private static RawStoreIndexDefinition Ix(string name, params RawStoreIndexColumn[] columns) =>
        new(name, RawStoreIndexKind.Index, columns);

    private static RawStoreIndexColumn Desc(string name) => new(name, Descending: true);

    private static RawStoreForeignKeyDefinition Fk(string name, string[] columns, string referenceTable, string[] referenceColumns) =>
        new(name, columns, referenceTable, referenceColumns);

    private static RawStoreCheckDefinition Ck(string name, string expression) => new(name, expression);
}
