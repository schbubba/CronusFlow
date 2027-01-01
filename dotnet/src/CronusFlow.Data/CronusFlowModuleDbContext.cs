using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CronusFlow.Data;

/// <summary>Base convention for module-owned EF Core contexts. Never contains domain entities.</summary>
public abstract class CronusFlowModuleDbContext : DbContext
{
    protected CronusFlowModuleDbContext(DbContextOptions options) : base(options)
    {
    }

    public DataScope? ActiveScope { get; private set; }

    public bool HasActiveScope => ActiveScope is not null;

    public bool ActiveScopeIsTrusted => ActiveScope?.IsTrusted == true;

    public bool ActiveScopeOrganizationIsActive =>
        ActiveScope?.OrganizationAvailability == OrganizationAvailability.Active;

    public string? ActiveScopeOrganizationId => ActiveScope?.OrganizationId;

    public string? ActiveScopeProjectId => ActiveScope?.ProjectId;

    public void UseScope(DataScope scope)
    {
        DataScopeGuard.ValidateScope(scope);
        ActiveScope = scope;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<CronusFlowSchemaState>(entity =>
        {
            entity.ToTable("storyforge_schema");
            entity.HasKey(item => item.ModuleName);
            entity.Property(item => item.ModuleName)
                .HasColumnName("module_name")
                .HasMaxLength(64)
                .IsRequired();
            entity.Property(item => item.SchemaVersion)
                .HasColumnName("schema_version")
                .IsRequired();
            entity.Property(item => item.Provider)
                .HasColumnName("provider")
                .HasMaxLength(32)
                .IsRequired();
            entity.Property(item => item.InitializedAt)
                .HasColumnName("initialized_at")
                .HasMaxLength(64)
                .IsRequired();
        });
        modelBuilder.ApplyCronusFlowConventions();
    }

    public void ValidateScopeForSave()
    {
        var entries = ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(entry => entry.Entity)
            .ToArray();
        DataScopeGuard.ValidateWrite(
            ActiveScope,
            entries,
            entries.Length == 0);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateScopeForSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override int SaveChanges()
    {
        ValidateScopeForSave();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ValidateScopeForSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ValidateScopeForSave();
        return base.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CronusFlowScopeSaveInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Validate(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Validate(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Validate(DbContext? context)
    {
        if (context is not CronusFlowModuleDbContext moduleContext)
        {
            throw new DataScopeException("A scoped module DbContext is required for database writes.");
        }

        moduleContext.ValidateScopeForSave();
    }
}

public static class CronusFlowQueryFilters
{
    public static void ApplyOrganizationScope<TEntity>(
        ModelBuilder modelBuilder,
        CronusFlowModuleDbContext context,
        System.Linq.Expressions.Expression<Func<TEntity, string>> organizationId,
        System.Linq.Expressions.Expression<Func<TEntity, string?>>? projectId = null) where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(organizationId);
        var parameter = organizationId.Parameters[0];
        var contextExpression = System.Linq.Expressions.Expression.Constant(context);
        var scopeExists = System.Linq.Expressions.Expression.Property(
            contextExpression,
            nameof(CronusFlowModuleDbContext.HasActiveScope));
        var active = System.Linq.Expressions.Expression.Property(
            contextExpression,
            nameof(CronusFlowModuleDbContext.ActiveScopeOrganizationIsActive));
        var scopeOrganization = System.Linq.Expressions.Expression.Property(
            contextExpression,
            nameof(CronusFlowModuleDbContext.ActiveScopeOrganizationId));
        var organizationMatches = System.Linq.Expressions.Expression.Equal(
            scopeOrganization,
            ReplaceParameter(organizationId.Body, organizationId.Parameters[0], parameter));
        System.Linq.Expressions.Expression projectMatches = System.Linq.Expressions.Expression.Constant(true);
        if (projectId is not null)
        {
            var scopeProject = System.Linq.Expressions.Expression.Property(
                contextExpression,
                nameof(CronusFlowModuleDbContext.ActiveScopeProjectId));
            var scopeProjectIsNull = System.Linq.Expressions.Expression.Equal(
                scopeProject,
                System.Linq.Expressions.Expression.Constant(null, typeof(string)));
            var entityProject = ReplaceParameter(projectId.Body, projectId.Parameters[0], parameter);
            var matchingProject = System.Linq.Expressions.Expression.Equal(scopeProject, entityProject);
            projectMatches = System.Linq.Expressions.Expression.OrElse(scopeProjectIsNull, matchingProject);
        }

        var scopeOrganizationIsNull = System.Linq.Expressions.Expression.Equal(
            scopeOrganization,
            System.Linq.Expressions.Expression.Constant(null, typeof(string)));
        var organizationAllowed = System.Linq.Expressions.Expression.OrElse(
            scopeOrganizationIsNull,
            organizationMatches);
        var allowed = System.Linq.Expressions.Expression.AndAlso(
            scopeExists,
            System.Linq.Expressions.Expression.AndAlso(
                active,
                System.Linq.Expressions.Expression.AndAlso(organizationAllowed, projectMatches)));
        var lambda = System.Linq.Expressions.Expression.Lambda<Func<TEntity, bool>>(allowed, parameter);
        modelBuilder.Entity<TEntity>().HasQueryFilter(lambda);
    }

    public static void ApplyOrganizationScope<TEntity>(
        ModelBuilder modelBuilder,
        CronusFlowModuleDbContext context) where TEntity : class, IOrganizationScopedEntity
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(TEntity), "entity");
        var organization = System.Linq.Expressions.Expression.Property(
            System.Linq.Expressions.Expression.Convert(parameter, typeof(IOrganizationScopedEntity)),
            nameof(IOrganizationScopedEntity.OrganizationId));
        var organizationSelector = System.Linq.Expressions.Expression.Lambda<Func<TEntity, string>>(
            organization,
            parameter);
        System.Linq.Expressions.Expression<Func<TEntity, string?>>? projectSelector = null;
        if (typeof(IProjectScopedEntity).IsAssignableFrom(typeof(TEntity)))
        {
            var project = System.Linq.Expressions.Expression.Property(
                System.Linq.Expressions.Expression.Convert(parameter, typeof(IProjectScopedEntity)),
                nameof(IProjectScopedEntity.ProjectId));
            projectSelector = System.Linq.Expressions.Expression.Lambda<Func<TEntity, string?>>(
                project,
                parameter);
        }

        ApplyOrganizationScope(modelBuilder, context, organizationSelector, projectSelector);
    }

    private static System.Linq.Expressions.Expression ReplaceParameter(
        System.Linq.Expressions.Expression expression,
        System.Linq.Expressions.ParameterExpression oldParameter,
        System.Linq.Expressions.ParameterExpression newParameter)
    {
        var visitor = new ParameterReplacer(oldParameter, newParameter);
        return visitor.Visit(expression);
    }

    private sealed class ParameterReplacer : System.Linq.Expressions.ExpressionVisitor
    {
        private readonly System.Linq.Expressions.ParameterExpression _oldParameter;
        private readonly System.Linq.Expressions.ParameterExpression _newParameter;

        public ParameterReplacer(
            System.Linq.Expressions.ParameterExpression oldParameter,
            System.Linq.Expressions.ParameterExpression newParameter)
        {
            _oldParameter = oldParameter;
            _newParameter = newParameter;
        }

        protected override System.Linq.Expressions.Expression VisitParameter(
            System.Linq.Expressions.ParameterExpression node) =>
            ReferenceEquals(node, _oldParameter) ? _newParameter : base.VisitParameter(node);
    }
}
