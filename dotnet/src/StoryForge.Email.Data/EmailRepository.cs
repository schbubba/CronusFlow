using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Email;

namespace StoryForge.Email.Data;

/// <summary>EF Core repository for email.db compatibility operations and read models.</summary>
internal sealed partial class EmailRepository :
    IEmailStore,
    IEmailConnectionRepository,
    IEmailWorkflowRepository,
    IEmailInboundRepository,
    IEmailIdempotencyRepository,
    IEmailReadQueries
{
    private static readonly string[] OrganizationTables =
    [
        "email_trigger_jobs",
        "email_inbound_receipts",
        "email_inbound_cursors",
        "email_inbound_bindings",
        "email_send_exceptions",
        "email_send_outbox",
        "email_draft_approvals",
        "email_draft_versions",
        "email_drafts",
        "email_idempotency",
        "email_connection_grants",
        "email_connections",
    ];

    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public EmailRepository(string databasePath, TrustedDataScopeSource? trustedScopes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = trustedScopes ?? EmailModuleDatabase.CreateHostTrustedScopeSource();
    }

    public string DatabasePath => _databasePath;

    public int SchemaVersion => EmailLimits.SchemaVersion;

    private EmailDbContext Open(string organizationId)
    {
        var context = EmailModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        return context;
    }

    private EmailDbContext OpenTrusted(string purpose = "background-worker", string? organizationId = null)
    {
        var context = EmailModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope(purpose, organizationId));
        return context;
    }

    private static bool IsUnique(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static void RequireScopedId(string? value, string name) =>
        _ = EmailValidation.RequireSafeId(value, name);

    private static EmailConnectionRecord ToConnection(EmailConnectionEntity entity) =>
        new(
            entity.OrganizationId,
            entity.ConnectionId,
            entity.Name,
            entity.ProviderKind,
            entity.Status,
            entity.ConfigJson,
            entity.SecretReference,
            entity.GrantedScopesJson,
            entity.CapabilitiesJson,
            entity.AccountLabel,
            entity.Version,
            entity.VerifiedAt,
            entity.LastVerifiedAt,
            entity.LastErrorCode,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RevokedAt);

    private static EmailConnectionEntity ToEntity(EmailConnectionRecord record) =>
        new()
        {
            OrganizationId = record.OrganizationId,
            ConnectionId = record.ConnectionId,
            Name = record.Name,
            ProviderKind = record.ProviderKind,
            Status = record.Status,
            ConfigJson = record.ConfigJson,
            SecretReference = record.SecretReference,
            GrantedScopesJson = record.GrantedScopesJson,
            CapabilitiesJson = record.CapabilitiesJson,
            AccountLabel = record.AccountLabel,
            Version = record.Version,
            VerifiedAt = record.VerifiedAt,
            LastVerifiedAt = record.LastVerifiedAt,
            LastErrorCode = record.LastErrorCode,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RevokedAt = record.RevokedAt,
        };

    private static EmailConnectionGrantRecord ToGrant(EmailConnectionGrantEntity entity)
    {
        var operations = JsonSerializer.Deserialize<string[]>(entity.OperationsJson) ?? [];
        return new EmailConnectionGrantRecord(
            entity.OrganizationId,
            entity.GrantId,
            entity.ConnectionId,
            entity.ProjectId,
            operations,
            entity.Status,
            entity.Version,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RevokedAt);
    }

    private static EmailIdempotencyRecord ToIdempotency(EmailIdempotencyEntity entity) =>
        new(
            entity.OrganizationId,
            entity.Route,
            entity.IdempotencyKey,
            entity.RequestFingerprint,
            entity.ResponseStatus,
            entity.ResponseContentType,
            entity.ResponseLocation,
            entity.ResponseBody,
            entity.ResourceId,
            entity.CreatedAt);

    private static string CanonicalConfig(string providerKind, string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            throw new EmailValidationException("config is required.");
        }

        try
        {
            using var document = JsonDocument.Parse(configJson);
            return EmailValidation.CanonicalConfigJson(providerKind, document.RootElement);
        }
        catch (JsonException)
        {
            throw new EmailValidationException("config must be valid JSON.");
        }
    }

    private static string NormalizeJsonArray(string? json, string name)
    {
        var value = string.IsNullOrWhiteSpace(json) ? "[]" : json;
        if (Encoding.UTF8.GetByteCount(value) > 4096)
        {
            throw new EmailValidationException($"{name} is too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Array
                || document.RootElement.EnumerateArray().Any(
                    item => item.ValueKind != JsonValueKind.String))
            {
                throw new EmailValidationException($"{name} must be a JSON string array.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException($"{name} must be valid JSON.");
        }

        return value;
    }

    private static string? NormalizeNullableText(string? value, int maximum, string name)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < 1 || trimmed.Length > maximum
            || trimmed.Any(char.IsControl))
        {
            throw new EmailValidationException($"{name} must be bounded printable text.");
        }

        return trimmed;
    }

    private static string? NormalizeErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim().ToLowerInvariant();
        if (code.Length > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("lastErrorCode must be a safe error code.");
        }

        return code;
    }

    private static string RequireRoute(string? value)
    {
        var route = (value ?? string.Empty).Trim();
        if (route.Length is < 1 or > 256 || route.Any(char.IsControl))
        {
            throw new EmailValidationException("route must be bounded printable text.");
        }

        return route;
    }

    private static string RequireIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > EmailLimits.MaxIdempotencyKeyLength
            || !value.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':'))
        {
            throw new EmailValidationException("idempotencyKey is invalid.");
        }

        return value;
    }

    private static string RequireErrorCode(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (code.Length is < 1 or > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("errorCode must be a safe error code.");
        }

        return code;
    }

    private static string BoundError(string? value)
    {
        var text = (value ?? "The email operation failed.").Trim();
        if (text.Length is < 1 or > 500 || text.Any(char.IsControl))
        {
            return "The email operation failed.";
        }

        return text;
    }

    private static string? BoundOptional(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > max || text.Any(char.IsControl))
        {
            throw new EmailValidationException("Provider identifier is not valid.");
        }

        return text;
    }

    private static TimeSpan BackoffFor(int attempts)
    {
        var seconds = 30 * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, 15 * 60));
    }

    public void Initialize()
    {
        var existingVersions = ReadLegacyVersions();
        var knownUnsupported = existingVersions
            .Where(version => version < 1 || version > EmailLimits.SchemaVersion)
            .Order()
            .ToArray();
        if (knownUnsupported.Length > 0)
        {
            throw new EmailSchemaVersionException(
                $"The email database schema version(s) {string.Join(", ", knownUnsupported)} "
                + $"are not supported; this host reads version {SchemaVersion}.");
        }

        var directory = Path.GetDirectoryName(_databasePath)!;
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory));
        try
        {
            coordinator.MigrateAsync([EmailModuleDatabase.CreateDescriptor()], CancellationToken.None)
                .ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (StoryForgeMigrationException exception)
        {
            var versions = ReadLegacyVersions();
            var unsupported = versions
                .Where(version => version < 1 || version > EmailLimits.SchemaVersion)
                .Order()
                .ToArray();
            if (unsupported.Length > 0)
            {
                throw new EmailSchemaVersionException(
                    $"The email database schema version(s) {string.Join(", ", unsupported)} "
                    + $"are not supported; this host reads version {SchemaVersion}.");
            }

            if (exception.Code == "migration_history_unknown")
            {
                throw new EmailSchemaVersionException(exception.Message);
            }

            throw;
        }
    }

    private int[] ReadLegacyVersions()
    {
        try
        {
            using var context = OpenTrusted("recovery");
            return context.Migrations.AsNoTracking().Select(item => item.Version).ToArray();
        }
        catch (SqliteException)
        {
            return [];
        }
    }

    public IReadOnlyList<EmailMigrationRecord> AppliedMigrations()
    {
        using var context = OpenTrusted("recovery");
        return context.Migrations.AsNoTracking()
            .OrderBy(item => item.Version)
            .ToList()
            .Select(item => new EmailMigrationRecord(item.Version, item.Name, item.AppliedAt))
            .ToArray();
    }

    public int PurgeOrganization(string organizationId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge", organizationId);
            using var transaction = context.Database.BeginTransaction();
            var removed = 0;
            removed += context.TriggerJobs.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.InboundReceipts.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.InboundCursors.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.InboundBindings.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.SendExceptions.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.Sends.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.DraftApprovals.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.DraftVersions.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.Drafts.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.IdempotencyKeys.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.ConnectionGrants.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.Connections.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            transaction.Commit();
            return removed;
        }
    }

    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge");
            using var transaction = context.Database.BeginTransaction();
            var removed = 0;
            removed += context.TriggerJobs.ExecuteDelete();
            removed += context.InboundReceipts.ExecuteDelete();
            removed += context.InboundCursors.ExecuteDelete();
            removed += context.InboundBindings.ExecuteDelete();
            removed += context.SendExceptions.ExecuteDelete();
            removed += context.Sends.ExecuteDelete();
            removed += context.DraftApprovals.ExecuteDelete();
            removed += context.DraftVersions.ExecuteDelete();
            removed += context.Drafts.ExecuteDelete();
            removed += context.IdempotencyKeys.ExecuteDelete();
            removed += context.ConnectionGrants.ExecuteDelete();
            removed += context.Connections.ExecuteDelete();
            transaction.Commit();
            return removed;
        }
    }

    public int DisableAllForRestore(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("restore");
            return context.Connections
                .Where(item => item.Status != EmailConnectionStatuses.Revoked)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailConnectionStatuses.Disabled)
                    .SetProperty(item => item.VerifiedAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastVerifiedAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastErrorCode, (string?)null)
                    .SetProperty(item => item.Version, item => item.Version + 1)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
        }
    }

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

    public bool TryGetIdempotency(
        string organizationId,
        string route,
        string idempotencyKey,
        out EmailIdempotencyRecord record,
        DateTimeOffset? now = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        route = RequireRoute(route);
        idempotencyKey = RequireIdempotencyKey(idempotencyKey);
        var cutoff = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            var entity = context.IdempotencyKeys.AsNoTracking().SingleOrDefault(
                item => item.OrganizationId == organizationId
                    && item.Route == route
                    && item.IdempotencyKey == idempotencyKey);
            if (entity is null)
            {
                record = null!;
                return false;
            }

            if (entity.ExpiresAt <= cutoff)
            {
                context.IdempotencyKeys
                    .Where(item => item.OrganizationId == organizationId
                        && item.Route == route
                        && item.IdempotencyKey == idempotencyKey)
                    .ExecuteDelete();
                record = null!;
                return false;
            }

            record = ToIdempotency(entity);
            return true;
        }
    }

    public void SaveIdempotency(EmailIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = EmailValidation.RequireSafeId(record.OrganizationId, "organizationId");
        var route = RequireRoute(record.Route);
        var key = RequireIdempotencyKey(record.IdempotencyKey);
        var fingerprint = record.RequestFingerprint;
        if (string.IsNullOrEmpty(fingerprint) || fingerprint.Length != 64
            || fingerprint.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new EmailValidationException("requestFingerprint must be 64 hexadecimal characters.");
        }

        fingerprint = fingerprint.ToLowerInvariant();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var expiresAt = createdAt.AddHours(EmailLimits.IdempotencyRetentionHours);
        lock (_gate)
        {
            using var context = Open(organizationId);
            context.IdempotencyKeys.Add(new EmailIdempotencyEntity
            {
                OrganizationId = organizationId,
                Route = route,
                IdempotencyKey = key,
                RequestFingerprint = fingerprint,
                ResponseStatus = record.ResponseStatus,
                ResponseContentType = record.ResponseContentType,
                ResponseLocation = record.ResponseLocation,
                ResponseBody = record.ResponseBody,
                ResourceId = record.ResourceId,
                CreatedAt = createdAt,
                ExpiresAt = expiresAt,
            });
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException("An idempotency record with this key already exists.");
            }
        }
    }

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        var cutoffUtc = cutoff.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.IdempotencyKeys
                .Where(item => item.OrganizationId == organizationId && item.CreatedAt < cutoffUtc)
                .ExecuteDelete();
        }
    }

    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        var cutoffUtc = cutoff.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge");
            return context.IdempotencyKeys.Where(item => item.CreatedAt < cutoffUtc).ExecuteDelete();
        }
    }

    public void RestoreConnection(EmailConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", record.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            context.Connections
                .Where(item => item.OrganizationId == record.OrganizationId
                    && item.ConnectionId == record.ConnectionId)
                .ExecuteDelete();
            context.Connections.Add(ToEntity(record));
            context.SaveChanges();
            transaction.Commit();
        }
    }

    public void DeleteConnectionForRollback(string organizationId, string connectionId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", organizationId);
            using var transaction = context.Database.BeginTransaction();
            context.ConnectionGrants
                .Where(item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                .ExecuteDelete();
            context.Connections
                .Where(item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                .ExecuteDelete();
            transaction.Commit();
        }
    }

    public void RestoreGrant(EmailConnectionGrantRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", record.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            context.ConnectionGrants
                .Where(item => item.OrganizationId == record.OrganizationId
                    && ((item.ConnectionId == record.ConnectionId && item.ProjectId == record.ProjectId)
                        || item.GrantId == record.GrantId))
                .ExecuteDelete();
            context.ConnectionGrants.Add(new EmailConnectionGrantEntity
            {
                OrganizationId = record.OrganizationId,
                GrantId = record.GrantId,
                ConnectionId = record.ConnectionId,
                ProjectId = record.ProjectId,
                OperationsJson = JsonSerializer.Serialize(record.Operations),
                Status = record.Status,
                Version = record.Version,
                CreatedAt = record.CreatedAt.ToUniversalTime(),
                UpdatedAt = record.UpdatedAt.ToUniversalTime(),
                RevokedAt = record.RevokedAt?.ToUniversalTime(),
            });
            context.SaveChanges();
            transaction.Commit();
        }
    }

    public void DeleteGrantForRollback(
        string organizationId,
        string connectionId,
        string projectId,
        string? grantId = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        projectId = EmailValidation.RequireSafeId(projectId, "projectId");
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", organizationId);
            if (grantId is null)
            {
                context.ConnectionGrants
                    .Where(item => item.OrganizationId == organizationId
                        && item.ConnectionId == connectionId
                        && item.ProjectId == projectId)
                    .ExecuteDelete();
            }
            else
            {
                context.ConnectionGrants
                    .Where(item => item.OrganizationId == organizationId && item.GrantId == grantId)
                    .ExecuteDelete();
            }
        }
    }

    public void RollbackDecision(string organizationId, string draftId, string approvalId, int originalVersion, DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            context.Sends
                .Where(item => item.OrganizationId == organizationId && item.ApprovalId == approvalId)
                .ExecuteDelete();
            context.DraftApprovals
                .Where(item => item.OrganizationId == organizationId && item.ApprovalId == approvalId)
                .ExecuteDelete();
            context.Drafts
                .Where(item => item.OrganizationId == organizationId && item.DraftId == draftId)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailDraftStatuses.PendingApproval)
                    .SetProperty(item => item.Version, originalVersion)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
            transaction.Commit();
        }
    }
}
