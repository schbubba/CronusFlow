using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

/// <summary>EF Core repository for email.db compatibility operations and read models.</summary>
internal sealed partial class EmailRepository :
    IEmailStore,
    IEmailConnectionRepository,
    IEmailWorkflowRepository,
    IEmailInboundRepository,
    IEmailIdempotencyRepository,
    IEmailReadQueries
{
    private static EmailConnectionGrantEntity? ReadGrantEntity(
        EmailDbContext context,
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked) =>
        context.ConnectionGrants
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.ProjectId == projectId
                && (includeRevoked || item.Status == EmailGrantStatuses.Active))
            .OrderBy(item => item.Status == EmailGrantStatuses.Active ? 0 : 1)
            .ThenByDescending(item => item.Version)
            .FirstOrDefault();

    private static EmailConnectionGrantRecord? ReadGrant(
        EmailDbContext context,
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked) =>
        ReadGrantEntity(context, organizationId, connectionId, projectId, includeRevoked) is { } entity
            ? ToGrant(entity)
            : null;

    private static EmailConnectionGrantRecord? ReadGrantById(
        EmailDbContext context, string organizationId, string grantId) =>
        context.ConnectionGrants.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.GrantId == grantId)
            is { } entity ? ToGrant(entity) : null;

    public EmailConnectionGrantRecord SetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        IReadOnlyList<string>? operations,
        int? expectedVersion,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        projectId = EmailValidation.RequireSafeId(projectId, "projectId");
        var normalizedOperations = EmailValidation.NormalizeGrantOperations(operations);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var owner = context.Connections.AsNoTracking().SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (owner.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot receive project grants.");
            }

            var existing = ReadGrantEntity(
                context, organizationId, connectionId, projectId, includeRevoked: true);
            if (existing is not null && existing.Status == EmailGrantStatuses.Active)
            {
                if (expectedVersion is null || existing.Version != expectedVersion.Value)
                {
                    throw new EmailVersionConflictException();
                }

                existing.OperationsJson = JsonSerializer.Serialize(normalizedOperations);
                existing.Version += 1;
                existing.UpdatedAt = now;
                try
                {
                    context.SaveChanges();
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new EmailVersionConflictException();
                }

                transaction.Commit();
                return ReadGrantById(context, organizationId, existing.GrantId)!;
            }

            if (existing is not null && expectedVersion is not null
                && existing.Version != expectedVersion.Value)
            {
                throw new EmailVersionConflictException();
            }

            var grantId = EmailIds.NewGrantId();
            if (existing is not null)
            {
                existing.GrantId = grantId;
                existing.OperationsJson = JsonSerializer.Serialize(normalizedOperations);
                existing.Status = EmailGrantStatuses.Active;
                existing.Version += 1;
                existing.UpdatedAt = now;
                existing.RevokedAt = null;
                try
                {
                    context.SaveChanges();
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new EmailVersionConflictException();
                }

                transaction.Commit();
                return ReadGrantById(context, organizationId, grantId)!;
            }

            context.ConnectionGrants.Add(new EmailConnectionGrantEntity
            {
                OrganizationId = organizationId,
                GrantId = grantId,
                ConnectionId = connectionId,
                ProjectId = projectId,
                OperationsJson = JsonSerializer.Serialize(normalizedOperations),
                Status = EmailGrantStatuses.Active,
                Version = 1,
                CreatedAt = now,
                UpdatedAt = now,
                RevokedAt = null,
            });
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException("An active grant already exists for this project.");
            }

            transaction.Commit();
            return ReadGrantById(context, organizationId, grantId)!;
        }
    }

    public EmailConnectionGrantRecord? GetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked = false)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        projectId = EmailValidation.RequireSafeId(projectId, "projectId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadGrant(context, organizationId, connectionId, projectId, includeRevoked);
        }
    }

    public IReadOnlyList<EmailConnectionGrantRecord> ListGrants(
        string organizationId,
        string connectionId,
        bool includeRevoked = false)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.ConnectionGrants.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.ConnectionId == connectionId);
            if (!includeRevoked)
            {
                query = query.Where(item => item.Status == EmailGrantStatuses.Active);
            }

            return query
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.GrantId)
                .ToList()
                .Select(ToGrant)
                .ToArray();
        }
    }

    public EmailConnectionGrantRecord RevokeGrant(
        string organizationId,
        string connectionId,
        string projectId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        projectId = EmailValidation.RequireSafeId(projectId, "projectId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var grant = ReadGrantEntity(
                context, organizationId, connectionId, projectId, includeRevoked: true)
                ?? throw new EmailNotFoundException("The email project grant was not found.");
            if (grant.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (grant.Status == EmailGrantStatuses.Active)
            {
                grant.Status = EmailGrantStatuses.Revoked;
                grant.Version = expectedVersion + 1;
                grant.UpdatedAt = now;
                grant.RevokedAt = now;
                try
                {
                    context.SaveChanges();
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new EmailVersionConflictException();
                }
            }

            transaction.Commit();
            return ReadGrantById(context, organizationId, grant.GrantId)!;
        }
    }
}
