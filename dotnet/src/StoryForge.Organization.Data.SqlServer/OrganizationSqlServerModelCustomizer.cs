using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Organization.Data;

namespace StoryForge.Organization.Data.SqlServer;

/// <summary>
/// Applies SQL Server-only model policy to the provider-neutral Organization
/// EF model: translated check expressions, computed unique-key columns and the
/// SQL Server expression/filtered indexes.
/// </summary>
internal sealed class OrganizationSqlServerModelCustomizer : RelationalModelCustomizer
{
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
        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var check in entityType.GetCheckConstraints().ToArray())
            {
                var name = check.Name;
                if (name is null)
                {
                    continue;
                }

                var sql = OrganizationSqlServerDialect.TranslateCheck(check.Sql);
                entityType.RemoveCheckConstraint(name);
                entityType.AddCheckConstraint(name, sql);
            }
        }

        ConfigureSqlServerSchema(modelBuilder);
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
                .HasMaxLength(450)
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
                .HasMaxLength(450)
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
        sql = LengthPattern.Replace(sql, "LEN($1)");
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
