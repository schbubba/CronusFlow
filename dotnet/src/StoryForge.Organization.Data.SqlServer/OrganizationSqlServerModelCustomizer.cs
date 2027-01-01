using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Organization.Data;

namespace StoryForge.Organization.Data.SqlServer;

/// <summary>
/// Applies SQL Server-only model policy to the provider-neutral Organization
/// EF model: translated check expressions, computed unique-key columns, direct
/// tenant ownership keys for the template hierarchy and the SQL Server
/// expression/filtered indexes.
/// </summary>
internal sealed class OrganizationSqlServerModelCustomizer : RelationalModelCustomizer
{
    private static readonly string[] TemplateOwnershipTables =
    [
        "organization_templates",
        "organization_template_versions",
        .. OrganizationSqlServerSchemaObjects.TemplateChildTables,
    ];

    private const int TimestampMaxLength = 33;
    private const int DateMaxLength = 10;
    private const int ConventionIndexedMaxLength = 450;
    private const string LargeJsonColumnType = "nvarchar(max)";
    private const string BinaryCollation = "Latin1_General_100_BIN2";

    private static readonly Regex LengthLimitPattern = new(
        @"length\(\s*(?:trim\(\s*)?(?<column>[A-Za-z_][A-Za-z0-9_]*)\s*\)?\s*\)\s*(?:BETWEEN\s+\d+\s+AND\s+|=\s*)(?<limit>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EnumInPattern = new(
        @"(?<![A-Za-z0-9_])(?<column>[A-Za-z_][A-Za-z0-9_]*)\s+IN\s*\((?<values>[^)]*)\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex QuotedLiteralPattern = new(
        @"^'(?<value>(?:''|[^'])*)'$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] TemplateIdPropertyNames =
    [
        "TemplateId",
        "TemplateVersionId",
        "TemplateJobDefId",
        "TemplateUnitDefId",
        "ParentTemplateUnitDefId",
        "TemplatePositionDefId",
        "ReportsToTemplatePositionDefId",
        "TemplateRoleDefId",
        "TemplateResponsibilityDefId",
        "TargetTemplateUnitDefId",
        "TargetTemplatePositionDefId",
        "TargetTemplateRoleDefId",
        "RequirementId",
        "AssociationId",
        "ExpectationId",
        "AdoptionId",
        "FromVersionId",
        "ToVersionId",
    ];

    public OrganizationSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);
        base.Customize(modelBuilder, context);

        var model = (IMutableModel)modelBuilder.Model;
        var checkLengths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var enumLengths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            foreach (var check in entityType.GetCheckConstraints().ToArray())
            {
                if (table is not null)
                {
                    CollectStringLengthLimits(
                        table,
                        check.Sql,
                        checkLengths,
                        enumLengths);
                }

                var name = check.Name;
                if (name is null)
                {
                    continue;
                }

                var sqliteSql = string.Equals(
                    table,
                    "organization_relationships",
                    StringComparison.Ordinal)
                    ? check.Sql.Replace(
                        "source_organization_id",
                        "organization_id",
                        StringComparison.Ordinal)
                    : check.Sql;
                var sql = OrganizationSqlServerDialect.TranslateCheck(sqliteSql);
                entityType.RemoveCheckConstraint(name);
                entityType.AddCheckConstraint(name, sql);
            }
        }

        ConfigureSqlServerSchema(modelBuilder);
        ConfigureTemplateOwnership(modelBuilder, model);
        ConfigureStringLengths(modelBuilder, model, checkLengths, enumLengths);
        ConfigureCollations(modelBuilder, model);
    }

    private static void ConfigureSqlServerSchema(ModelBuilder modelBuilder)
    {
        var templateEntity = modelBuilder.Model.GetEntityTypes()
            .Single(entityType => entityType.GetTableName() == "organization_templates");
        modelBuilder.Entity(templateEntity.ClrType, entity =>
        {
            entity.Property("Key").HasMaxLength(128);
            entity.Property<string>("OwnerKeyScope")
                .HasColumnName("owner_key_scope")
                .HasMaxLength(128)
                .IsRequired()
                .HasComputedColumnSql("COALESCE([owner_organization_id], N'')", stored: true);
            entity.HasIndex("OwnerKeyScope", "Key")
                .HasDatabaseName("organization_templates_owner_key")
                .IsUnique();
        });

        var roleAssignmentEntity = modelBuilder.Model.GetEntityTypes()
            .Single(entityType => entityType.GetTableName() == "organizational_role_assignments");
        modelBuilder.Entity(roleAssignmentEntity.ClrType, entity =>
        {
            entity.Property("HolderKind").HasMaxLength(16);
            entity.Property("ScopeKind").HasMaxLength(16);
            entity.Property("HumanMemberId").HasMaxLength(128);
            entity.Property("AgentId").HasMaxLength(128);
            entity.Property<string>("HolderKey")
                .HasColumnName("holder_key")
                .HasMaxLength(128)
                .IsRequired()
                .HasComputedColumnSql("COALESCE([human_member_id], [agent_id])", stored: true);
            entity.Property<string>("ScopeUnitKey")
                .HasColumnName("scope_unit_key")
                .HasMaxLength(128)
                .IsRequired()
                .HasComputedColumnSql("COALESCE([scope_unit_id], N'')", stored: true);
            entity.HasIndex(
                    "OrganizationId",
                    "OrgRoleId",
                    "HolderKind",
                    "HolderKey",
                    "ScopeKind",
                    "ScopeUnitKey")
                .HasDatabaseName("org_role_assignments_active_unique")
                .IsUnique()
                .HasFilter("status = 'active'");
        });
    }

    private static void CollectStringLengthLimits(
        string table,
        string sql,
        Dictionary<string, int> checkLengths,
        Dictionary<string, int> enumLengths)
    {
        foreach (Match match in LengthLimitPattern.Matches(sql))
        {
            if (!int.TryParse(
                    match.Groups["limit"].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var limit)
                || limit <= 0)
            {
                continue;
            }

            var key = LengthKey(table, match.Groups["column"].Value);
            checkLengths[key] = checkLengths.TryGetValue(key, out var existing)
                ? Math.Min(existing, limit)
                : limit;
        }

        foreach (Match match in EnumInPattern.Matches(sql))
        {
            var parts = match.Groups["values"].Value
                .Split(',')
                .Select(part => part.Trim())
                .ToArray();
            if (parts.Length == 0)
            {
                continue;
            }

            var maxLength = 0;
            var valid = true;
            foreach (var part in parts)
            {
                var literal = QuotedLiteralPattern.Match(part);
                if (!literal.Success)
                {
                    valid = false;
                    break;
                }

                var value = literal.Groups["value"].Value.Replace("''", "'", StringComparison.Ordinal);
                maxLength = Math.Max(maxLength, value.Length);
            }

            if (!valid || maxLength == 0)
            {
                continue;
            }

            var key = LengthKey(table, match.Groups["column"].Value);
            enumLengths[key] = enumLengths.TryGetValue(key, out var existing)
                ? Math.Max(existing, maxLength)
                : maxLength;
        }
    }

    private static string LengthKey(string table, string column) => $"{table}.{column}";

    private static void ConfigureStringLengths(
        ModelBuilder modelBuilder,
        IMutableModel model,
        IReadOnlyDictionary<string, int> checkLengths,
        IReadOnlyDictionary<string, int> enumLengths)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var property in entityType.GetProperties())
            {
                var column = property.GetColumnName();
                var key = LengthKey(table, column);
                var underlyingType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (underlyingType == typeof(DateTimeOffset))
                {
                    SetBoundedLength(
                        modelBuilder,
                        entityType,
                        property,
                        column,
                        TimestampMaxLength,
                        LargeJsonColumnType);
                    continue;
                }

                if (underlyingType == typeof(DateOnly))
                {
                    SetBoundedLength(
                        modelBuilder,
                        entityType,
                        property,
                        column,
                        DateMaxLength,
                        LargeJsonColumnType);
                    continue;
                }

                if (property.ClrType != typeof(string))
                {
                    continue;
                }

                var explicitMaxLength = property.GetMaxLength();
                if (explicitMaxLength is not null
                    && explicitMaxLength != ConventionIndexedMaxLength)
                {
                    continue;
                }

                if (!checkLengths.TryGetValue(key, out var maxLength)
                    && !enumLengths.TryGetValue(key, out maxLength))
                {
                    throw new InvalidOperationException(
                        $"The SQL Server Organization model has no bounded length policy for column '{table}.{column}'.");
                }

                SetBoundedLength(
                    modelBuilder,
                    entityType,
                    property,
                    column,
                    maxLength,
                    LargeJsonColumnType);
            }
        }
    }

    private static void SetBoundedLength(
        ModelBuilder modelBuilder,
        IMutableEntityType entityType,
        IReadOnlyProperty property,
        string column,
        int maxLength,
        string largeJsonColumnType)
    {
        var builder = modelBuilder.Entity(entityType.ClrType).Property(property.Name);
        if (maxLength > 4000)
        {
            builder.HasMaxLength(maxLength);
            builder.HasColumnType(largeJsonColumnType);
        }
        else
        {
            builder.HasMaxLength(maxLength);
        }
    }

    private static void ConfigureCollations(ModelBuilder modelBuilder, IMutableModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                var underlyingType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (property.ClrType != typeof(string)
                    && underlyingType != typeof(DateTimeOffset)
                    && underlyingType != typeof(DateOnly))
                {
                    continue;
                }

                modelBuilder.Entity(entityType.ClrType)
                    .Property(property.Name)
                    .UseCollation(BinaryCollation);
            }
        }
    }

    private static void ConfigureTemplateOwnership(ModelBuilder modelBuilder, IMutableModel model)
    {
        var entityByTable = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .ToDictionary(entityType => entityType.GetTableName()!, StringComparer.Ordinal);

        var relationshipEntity = entityByTable["organization_relationships"];
        modelBuilder.Entity(relationshipEntity.ClrType, entity =>
        {
            entity.Property("OrganizationId").HasColumnName("organization_id");
        });

        var templateEntities = entityByTable.Values
            .Where(entityType => entityType.GetTableName() is "organization_templates"
                or "organization_template_versions"
                or "organization_template_adoptions"
                or "template_instantiations"
                or "template_update_proposals"
                || OrganizationSqlServerSchemaObjects.TemplateChildTables.Contains(
                    entityType.GetTableName()!,
                    StringComparer.Ordinal))
            .ToArray();
        foreach (var entityType in templateEntities)
        {
            var builder = modelBuilder.Entity(entityType.ClrType);
            foreach (var propertyName in TemplateIdPropertyNames)
            {
                if (entityType.FindProperty(propertyName) is not null)
                {
                    builder.Property(propertyName).HasMaxLength(128);
                }
            }

            if (entityType.GetTableName() is "organization_template_adoptions"
                or "template_instantiations"
                or "template_update_proposals"
                && entityType.FindProperty("OrganizationId") is not null)
            {
                builder.Property("OrganizationId").HasMaxLength(128);
            }
        }

        foreach (var table in TemplateOwnershipTables)
        {
            var entityType = entityByTable[table];
            var builder = modelBuilder.Entity(entityType.ClrType);
            builder.Property<string>("OrganizationId")
                .HasColumnName("organization_id")
                .HasMaxLength(128)
                .IsRequired()
                .HasDefaultValueSql(
                    "CONVERT([nvarchar](128), SESSION_CONTEXT(N'organization_id'))");
            builder.ToTable(
                table,
                tableBuilder => tableBuilder.HasCheckConstraint(
                    $"ck_{table}_organization_id",
                    "LEN(organization_id) BETWEEN 1 AND 128"));
        }

        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties()
                         .Where(property => string.Equals(
                             property.GetColumnName(),
                             "organization_id",
                             StringComparison.OrdinalIgnoreCase))
                         .ToArray())
            {
                modelBuilder.Entity(entityType.ClrType)
                    .Property(property.Name)
                    .HasMaxLength(128);
            }
        }

        var templateEntityType = entityByTable["organization_templates"];
        var templateBuilder = modelBuilder.Entity(templateEntityType.ClrType);
        templateBuilder.ToTable(
            "organization_templates",
            tableBuilder => tableBuilder.HasCheckConstraint(
                "ck_organization_templates_11_ownership",
                $"([visibility] = 'platform' AND [owner_organization_id] IS NULL"
                + $" AND [organization_id] = '{OrganizationSqlServerSchemaObjects.PlatformOrganizationId}')"
                + " OR ([visibility] IN ('private', 'shared_future')"
                + " AND [owner_organization_id] IS NOT NULL"
                + " AND [organization_id] = [owner_organization_id])"));
        templateBuilder.HasAlternateKey("OrganizationId", "TemplateId")
            .HasName("ak_organization_templates_org_template");

        var versionEntityType = entityByTable["organization_template_versions"];
        var versionBuilder = modelBuilder.Entity(versionEntityType.ClrType);
        versionBuilder.HasAlternateKey("OrganizationId", "TemplateVersionId")
            .HasName("ak_organization_template_versions_org_version");
        RemoveSingleColumnForeignKey(versionEntityType, templateEntityType, "TemplateId");
        versionBuilder.HasOne(templateEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "TemplateId")
            .HasPrincipalKey("OrganizationId", "TemplateId")
            .HasConstraintName("fk_organization_template_versions_org_template")
            .OnDelete(DeleteBehavior.NoAction);

        foreach (var table in OrganizationSqlServerSchemaObjects.TemplateChildTables)
        {
            var childEntityType = entityByTable[table];
            RemoveSingleColumnForeignKey(childEntityType, versionEntityType, "TemplateVersionId");
            modelBuilder.Entity(childEntityType.ClrType)
                .HasOne(versionEntityType.ClrType)
                .WithMany()
                .HasForeignKey("OrganizationId", "TemplateVersionId")
                .HasPrincipalKey("OrganizationId", "TemplateVersionId")
                .HasConstraintName($"fk_{table}_org_version")
                .OnDelete(DeleteBehavior.NoAction);
        }

        var adoptionEntityType = entityByTable["organization_template_adoptions"];
        var adoptionBuilder = modelBuilder.Entity(adoptionEntityType.ClrType);
        adoptionBuilder.HasAlternateKey("OrganizationId", "AdoptionId")
            .HasName("ak_organization_template_adoptions_org_adoption");
        RemoveSingleColumnForeignKey(adoptionEntityType, versionEntityType, "TemplateVersionId");
        RemoveSingleColumnForeignKey(adoptionEntityType, templateEntityType, "TemplateId");
        adoptionBuilder.HasOne(versionEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "TemplateVersionId")
            .HasPrincipalKey("OrganizationId", "TemplateVersionId")
            .HasConstraintName("fk_organization_template_adoptions_org_version")
            .OnDelete(DeleteBehavior.NoAction);
        adoptionBuilder.HasOne(templateEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "TemplateId")
            .HasPrincipalKey("OrganizationId", "TemplateId")
            .HasConstraintName("fk_organization_template_adoptions_org_template")
            .OnDelete(DeleteBehavior.NoAction);

        var instantiationEntityType = entityByTable["template_instantiations"];
        RemoveSingleColumnForeignKey(instantiationEntityType, adoptionEntityType, "AdoptionId");
        RemoveSingleColumnForeignKey(instantiationEntityType, versionEntityType, "TemplateVersionId");
        var instantiationBuilder = modelBuilder.Entity(instantiationEntityType.ClrType);
        instantiationBuilder.HasOne(adoptionEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "AdoptionId")
            .HasPrincipalKey("OrganizationId", "AdoptionId")
            .HasConstraintName("fk_template_instantiations_org_adoption")
            .OnDelete(DeleteBehavior.NoAction);
        instantiationBuilder.HasOne(versionEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "TemplateVersionId")
            .HasPrincipalKey("OrganizationId", "TemplateVersionId")
            .HasConstraintName("fk_template_instantiations_org_version")
            .OnDelete(DeleteBehavior.NoAction);

        var proposalEntityType = entityByTable["template_update_proposals"];
        RemoveSingleColumnForeignKey(proposalEntityType, adoptionEntityType, "AdoptionId");
        RemoveSingleColumnForeignKey(proposalEntityType, versionEntityType, "FromVersionId");
        RemoveSingleColumnForeignKey(proposalEntityType, versionEntityType, "ToVersionId");
        var proposalBuilder = modelBuilder.Entity(proposalEntityType.ClrType);
        proposalBuilder.HasOne(adoptionEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "AdoptionId")
            .HasPrincipalKey("OrganizationId", "AdoptionId")
            .HasConstraintName("fk_template_update_proposals_org_adoption")
            .OnDelete(DeleteBehavior.NoAction);
        proposalBuilder.HasOne(versionEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "FromVersionId")
            .HasPrincipalKey("OrganizationId", "TemplateVersionId")
            .HasConstraintName("fk_template_update_proposals_org_from_version")
            .OnDelete(DeleteBehavior.NoAction);
        proposalBuilder.HasOne(versionEntityType.ClrType)
            .WithMany()
            .HasForeignKey("OrganizationId", "ToVersionId")
            .HasPrincipalKey("OrganizationId", "TemplateVersionId")
            .HasConstraintName("fk_template_update_proposals_org_to_version")
            .OnDelete(DeleteBehavior.NoAction);
    }

    private static void RemoveSingleColumnForeignKey(
        IMutableEntityType dependent,
        IMutableEntityType principal,
        string propertyName)
    {
        var foreignKeys = dependent.GetForeignKeys()
            .Where(foreignKey => foreignKey.PrincipalEntityType == principal
                && foreignKey.Properties.Count == 1
                && string.Equals(
                    foreignKey.Properties[0].Name,
                    propertyName,
                    StringComparison.Ordinal))
            .ToArray();
        foreach (var foreignKey in foreignKeys)
        {
            dependent.RemoveForeignKey(foreignKey);
        }
    }
}

internal static class OrganizationSqlServerDialect
{
    private static readonly Regex LengthTrimPattern = new(
        @"length\(\s*trim\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LengthPattern = new(
        @"length\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReservedKeyPattern = new(
        @"\bkey\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string TranslateCheck(string sqliteSql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteSql);
        var sql = sqliteSql.Replace(
            "content_hash NOT GLOB '*[^0-9a-f]*'",
            "content_hash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%'",
            StringComparison.Ordinal);
        sql = LengthTrimPattern.Replace(sql, "LEN(LTRIM(RTRIM($1)))");
        sql = LengthPattern.Replace(sql, "(LEN($1 + N'x') - 1)");
        sql = ReservedKeyPattern.Replace(sql, "[key]");
        if (Regex.IsMatch(
                sql,
                @"(?<![A-Za-z0-9_])length\(",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || Regex.IsMatch(
                sql,
                @"(?<![A-Za-z0-9_])trim\(",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || sql.Contains("GLOB", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The SQLite check expression was not fully translated for SQL Server: {sqliteSql}");
        }

        return sql;
    }
}
