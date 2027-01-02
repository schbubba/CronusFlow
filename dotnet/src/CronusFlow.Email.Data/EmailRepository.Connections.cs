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
    public EmailConnectionRecord CreateConnection(EmailConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = EmailValidation.RequireSafeId(record.OrganizationId, "organizationId");
        var connectionId = EmailValidation.RequireSafeId(record.ConnectionId, "connectionId");
        var name = EmailValidation.NormalizeName(record.Name);
        var providerKind = EmailValidation.ValidateProviderKind(record.ProviderKind);
        var configJson = CanonicalConfig(providerKind, record.ConfigJson);
        if (!EmailSecretReferences.IsValidForConnection(
                record.SecretReference, organizationId, connectionId))
        {
            throw new EmailValidationException(
                "secretReference must be the canonical vault://email reference for this connection.");
        }

        var status = record.Status?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!EmailConnectionStatuses.IsManageable(status))
        {
            throw new EmailValidationException("A new connection must start pending or disabled.");
        }

        if (record.VerifiedAt is not null || record.RevokedAt is not null)
        {
            throw new EmailValidationException("A new connection cannot be verified or revoked.");
        }

        var grantedScopes = NormalizeJsonArray(record.GrantedScopesJson, "grantedScopes");
        var capabilities = NormalizeJsonArray(record.CapabilitiesJson, "capabilities");
        var accountLabel = NormalizeNullableText(record.AccountLabel, 200, "accountLabel");
        var lastErrorCode = NormalizeErrorCode(record.LastErrorCode);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var activeCount = context.Connections.Count(
                item => item.OrganizationId == organizationId
                    && item.Status != EmailConnectionStatuses.Revoked);
            if (activeCount >= EmailLimits.MaxConnectionsPerOrganization)
            {
                throw new EmailValidationException(
                    $"An organization can have at most {EmailLimits.MaxConnectionsPerOrganization} non-revoked email connections.");
            }

            context.Connections.Add(new EmailConnectionEntity
            {
                OrganizationId = organizationId,
                ConnectionId = connectionId,
                Name = name,
                ProviderKind = providerKind,
                Status = status,
                ConfigJson = configJson,
                SecretReference = record.SecretReference,
                GrantedScopesJson = grantedScopes,
                CapabilitiesJson = capabilities,
                AccountLabel = accountLabel,
                Version = version,
                VerifiedAt = null,
                LastVerifiedAt = null,
                LastErrorCode = lastErrorCode,
                CreatedAt = createdAt,
                UpdatedAt = updatedAt,
                RevokedAt = null,
            });
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException($"An email connection named '{name}' already exists.");
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailConflictException($"An email connection named '{name}' already exists.");
            }

            transaction.Commit();
        }

        return record with
        {
            OrganizationId = organizationId,
            ConnectionId = connectionId,
            Name = name,
            ProviderKind = providerKind,
            Status = status,
            ConfigJson = configJson,
            GrantedScopesJson = grantedScopes,
            CapabilitiesJson = capabilities,
            AccountLabel = accountLabel,
            LastErrorCode = lastErrorCode,
            Version = version,
            VerifiedAt = null,
            LastVerifiedAt = null,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            RevokedAt = null,
        };
    }

    private static EmailConnectionRecord? ReadConnection(
        EmailDbContext context, string organizationId, string connectionId) =>
        context.Connections.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
            is { } entity ? ToConnection(entity) : null;

    public EmailConnectionRecord? GetConnection(string organizationId, string connectionId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadConnection(context, organizationId, connectionId);
        }
    }

    public IReadOnlyList<EmailConnectionRecord> ListConnections(string organizationId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.Connections.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.ConnectionId)
                .ToList()
                .Select(ToConnection)
                .ToArray();
        }
    }

    public IReadOnlyList<EmailConnectionRecord> ListAllConnections()
    {
        lock (_gate)
        {
            using var context = OpenTrusted("recovery");
            return context.Connections.AsNoTracking()
                .OrderBy(item => item.OrganizationId)
                .ThenBy(item => item.ConnectionId)
                .ToList()
                .Select(ToConnection)
                .ToArray();
        }
    }

    public EmailConnectionRecord UpdateConnection(
        string organizationId,
        string connectionId,
        EmailConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(update);
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Connections.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot be changed.");
            }

            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            var name = update.Name is null
                ? current.Name
                : EmailValidation.NormalizeName(update.Name);
            var status = update.Status is null
                ? current.Status
                : EmailValidation.ValidateConnectionStatus(update.Status);
            if (status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("Use the disconnect route to revoke a connection.");
            }

            if (status == EmailConnectionStatuses.Active && current.VerifiedAt is null)
            {
                throw new EmailValidationException(
                    "A connection cannot become active before explicit verification.");
            }

            var config = update.ConfigJson is null
                ? current.ConfigJson
                : CanonicalConfig(current.ProviderKind, update.ConfigJson);
            var clearVerification = update.ClearVerification
                || !string.Equals(config, current.ConfigJson, StringComparison.Ordinal)
                || (status != current.Status && status != EmailConnectionStatuses.Active);
            if (clearVerification && status == EmailConnectionStatuses.Active)
            {
                if (update.Status is not null)
                {
                    throw new EmailValidationException(
                        "A connection cannot become active before explicit verification.");
                }

                status = EmailConnectionStatuses.Pending;
            }

            var verifiedAt = clearVerification ? null : current.VerifiedAt;
            var lastVerifiedAt = clearVerification ? null : current.LastVerifiedAt;
            if (status == EmailConnectionStatuses.Active && verifiedAt is null)
            {
                throw new EmailValidationException(
                    "A connection cannot become active before explicit verification.");
            }

            current.Name = name;
            current.Status = status;
            current.ConfigJson = config;
            current.GrantedScopesJson = update.GrantedScopesJson is null
                ? current.GrantedScopesJson
                : NormalizeJsonArray(update.GrantedScopesJson, "grantedScopes");
            current.CapabilitiesJson = update.CapabilitiesJson is null
                ? current.CapabilitiesJson
                : NormalizeJsonArray(update.CapabilitiesJson, "capabilities");
            current.AccountLabel = update.AccountLabel is null
                ? current.AccountLabel
                : NormalizeNullableText(update.AccountLabel, 200, "accountLabel");
            current.VerifiedAt = verifiedAt;
            current.LastVerifiedAt = lastVerifiedAt;
            current.LastErrorCode = update.LastErrorCode is null
                ? current.LastErrorCode
                : NormalizeErrorCode(update.LastErrorCode);
            current.Version = expectedVersion + 1;
            current.UpdatedAt = now;
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException($"An email connection named '{name}' already exists.");
            }

            transaction.Commit();
            return ToConnection(current);
        }
    }

    public EmailConnectionRecord MarkSecretChanged(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Connections.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot be changed.");
            }

            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            current.Status = current.Status == EmailConnectionStatuses.Disabled
                ? EmailConnectionStatuses.Disabled
                : EmailConnectionStatuses.Pending;
            current.VerifiedAt = null;
            current.LastVerifiedAt = null;
            current.LastErrorCode = null;
            current.Version = expectedVersion + 1;
            current.UpdatedAt = now;
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return ToConnection(current);
        }
    }

    public EmailConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Connections.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.Status != EmailConnectionStatuses.Revoked)
            {
                current.Status = EmailConnectionStatuses.Revoked;
                current.VerifiedAt = null;
                current.LastVerifiedAt = null;
                current.Version = expectedVersion + 1;
                current.UpdatedAt = now;
                current.RevokedAt = now;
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
            return ToConnection(current);
        }
    }

    public EmailConnectionRecord MarkConnectionVerified(
        string organizationId,
        string connectionId,
        int expectedVersion,
        string accountLabel,
        string capabilitiesJson,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        accountLabel = NormalizeNullableText(accountLabel, 200, "accountLabel")
            ?? throw new EmailValidationException("accountLabel is required.");
        capabilitiesJson = NormalizeJsonArray(capabilitiesJson, "capabilities");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Connections.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot be verified.");
            }

            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            current.Status = EmailConnectionStatuses.Active;
            current.AccountLabel = accountLabel;
            current.CapabilitiesJson = capabilitiesJson;
            current.VerifiedAt = nowUtc;
            current.LastVerifiedAt = nowUtc;
            current.LastErrorCode = null;
            current.Version = expectedVersion + 1;
            current.UpdatedAt = nowUtc;
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return ToConnection(current);
        }
    }

    public EmailConnectionRecord MarkConnectionError(
        string organizationId,
        string connectionId,
        string? errorCode,
        bool needsReauth,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        errorCode = NormalizeErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Connections.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                transaction.Rollback();
                return ToConnection(current);
            }

            current.Status = needsReauth ? EmailConnectionStatuses.NeedsReauth : current.Status;
            current.LastErrorCode = errorCode;
            if (needsReauth)
            {
                current.VerifiedAt = null;
            }

            current.Version += 1;
            current.UpdatedAt = nowUtc;
            context.SaveChanges();
            transaction.Commit();
            return ToConnection(current);
        }
    }
}
