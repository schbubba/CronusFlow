using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StoryForge.Data;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting.Data;

/// <summary>EF Core repository implementation for reporting.db.</summary>
internal sealed partial class ReportingRepository :
    IReportingDefinitionsRepository,
    IReportingGenerationRepository,
    IReportingReadQueries,
    IReportingTransaction
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private readonly ReportingDbContext _context;
    private readonly ReportLimits _limits;

    public ReportingRepository(ReportingDbContext context, ReportLimits limits)
    {
        _context = context;
        _limits = limits;
    }

    public IReportingDefinitionsRepository Definitions => this;
    public IReportingGenerationRepository Generations => this;
    public IReportingReadQueries Reads => this;

    public int SchemaVersion => ReportingModuleDatabase.LegacySchemaVersion;

    private async Task<IDbContextTransaction?> BeginIfNeededAsync(CancellationToken cancellationToken) =>
        _context.Database.CurrentTransaction is null
            ? await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;

    private static async Task CommitIfOwnedAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task<IReadOnlyList<ReportingMigrationRecord>> AppliedMigrationsAsync(
        CancellationToken cancellationToken)
    {
        var rows = await _context.Migrations.AsNoTracking()
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(item => new ReportingMigrationRecord(
            item.Version, item.Name, ParseTimestamp(item.AppliedAt))).ToArray();
    }

    private static string? Timestamp(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128 || organizationId.Any(char.IsControl))
        {
            throw new ArgumentException("organizationId is invalid.", nameof(organizationId));
        }
    }

    internal static void RequireOptionalId(string? value, string field)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        if (value.Length > 128 || value.Any(char.IsControl))
        {
            throw new ArgumentException($"{field} is invalid.", field);
        }
    }

    internal static void RequireIdempotencyKey(string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 128
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "idempotencyKey has an unsupported character.", nameof(value));
        }
    }

    internal static string RequireFingerprint(string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > 256 || value.Any(char.IsControl))
        {
            throw new ArgumentException("requestFingerprint is invalid.", nameof(value));
        }

        return value;
    }

    internal static string RequireSafeText(string? value, int maxLength, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > maxLength
            || value.Any(char.IsControl)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException($"{field} is invalid.", field);
        }

        return value;
    }

    internal static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.Length != 64 || value.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new ReportingValidationException(
                "A SHA-256 value must contain 64 hexadecimal characters.",
                "report.hash.invalid");
        }

        return value.ToLowerInvariant();
    }

    internal static void RequireListLimit(int limit)
    {
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
    }

    private static ReportDefinitionVersionRecord ToDefinitionRecord(
        ReportDefinitionVersionEntity entity)
    {
        ReportDefinition definition;
        try
        {
            definition = JsonSerializer.Deserialize<ReportDefinition>(
                    entity.DefinitionJson, Json)
                ?? throw new ReportingCorruptionException("A stored report definition is empty.");
        }
        catch (JsonException exception)
        {
            throw new ReportingCorruptionException(
                "A stored report definition is not valid JSON.",
                "report.definition.corrupt",
                exception);
        }

        return new ReportDefinitionVersionRecord(
            definition with { Status = entity.Status },
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            entity.PublishedAt is null ? null : ParseTimestamp(entity.PublishedAt),
            entity.ArchivedAt is null ? null : ParseTimestamp(entity.ArchivedAt));
    }

    private static ReportTemplateVersionRecord ToTemplateRecord(
        ReportTemplateVersionEntity entity)
    {
        ReportTemplate template;
        try
        {
            template = JsonSerializer.Deserialize<ReportTemplate>(
                    entity.TemplateJson, Json)
                ?? throw new ReportingCorruptionException("A stored report template is empty.");
        }
        catch (JsonException exception)
        {
            throw new ReportingCorruptionException(
                "A stored report template is not valid JSON.",
                "report.template.corrupt",
                exception);
        }

        return new ReportTemplateVersionRecord(
            template with { Status = entity.Status },
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            entity.PublishedAt is null ? null : ParseTimestamp(entity.PublishedAt),
            entity.ArchivedAt is null ? null : ParseTimestamp(entity.ArchivedAt));
    }

    private static string SerializeDefinition(ReportDefinition definition) =>
        JsonSerializer.Serialize(definition, Json);

    private static string SerializeTemplate(ReportTemplate template) =>
        JsonSerializer.Serialize(template, Json);

    public async Task<ReportDefinitionVersionRecord> CreateDefinitionDraftAsync(
        ReportDefinition definition,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(definition.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "New report definition versions must start as drafts.",
                "report.status.invalid");
        }

        ReportDefinitionValidator.Validate(definition);
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.DefinitionVersions.AsNoTracking()
            .AnyAsync(item => item.OrganizationId == definition.OrganizationId
                && item.ReportKey == definition.ReportKey
                && item.Version == definition.Version, cancellationToken).ConfigureAwait(false);
        if (existing)
        {
            throw new ReportingConflictException(
                $"Report definition '{definition.ReportKey}@{definition.Version}' already exists.",
                "report.version.exists");
        }

        var identity = await _context.Definitions
            .SingleOrDefaultAsync(item => item.OrganizationId == definition.OrganizationId
                && item.ReportKey == definition.ReportKey, cancellationToken).ConfigureAwait(false);
        if (identity is null)
        {
            _context.Definitions.Add(new ReportDefinitionEntity
            {
                OrganizationId = definition.OrganizationId,
                ReportKey = definition.ReportKey,
                CreatedAt = timestamp,
                UpdatedAt = timestamp,
                ArchivedAt = null,
            });
        }
        else
        {
            identity.UpdatedAt = timestamp;
            identity.ArchivedAt = null;
        }

        var version = new ReportDefinitionVersionEntity
        {
            OrganizationId = definition.OrganizationId,
            ReportKey = definition.ReportKey,
            Version = definition.Version,
            Status = ReportDefinitionStatuses.Draft,
            DefinitionJson = SerializeDefinition(definition),
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
            PublishedAt = null,
            ArchivedAt = null,
        };
        _context.DefinitionVersions.Add(version);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToDefinitionRecord(version);
    }

    public async Task<ReportDefinitionVersionRecord?> UpdateDefinitionDraftAsync(
        ReportDefinition definition,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(definition.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Published report definition versions are immutable.",
                "report.version.immutable");
        }

        ReportDefinitionValidator.Validate(definition);
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.DefinitionVersions
            .SingleOrDefaultAsync(item => item.OrganizationId == definition.OrganizationId
                && item.ReportKey == definition.ReportKey
                && item.Version == definition.Version, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (!string.Equals(existing.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal)
            || existing.PublishedAt is not null)
        {
            throw new ReportingConflictException(
                "Published report definition versions are immutable.",
                "report.version.immutable");
        }

        existing.DefinitionJson = SerializeDefinition(definition);
        existing.UpdatedAt = timestamp;
        var identity = await _context.Definitions
            .SingleOrDefaultAsync(item => item.OrganizationId == definition.OrganizationId
                && item.ReportKey == definition.ReportKey, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            identity.UpdatedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToDefinitionRecord(existing);
    }

    public async Task<ReportDefinitionVersionRecord?> PublishDefinitionVersionAsync(
        string organizationId,
        string reportKey,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.DefinitionVersions
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ReportKey == reportKey
                && item.Version == version, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(existing.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal)
            && existing.PublishedAt is not null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return ToDefinitionRecord(existing);
        }

        if (existing.PublishedAt is not null
            || !string.Equals(existing.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Archived report definition versions cannot be published.",
                "report.version.immutable");
        }

        existing.Status = ReportDefinitionStatuses.Published;
        existing.PublishedAt = timestamp;
        existing.UpdatedAt = timestamp;
        var identity = await _context.Definitions
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ReportKey == reportKey, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            identity.UpdatedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToDefinitionRecord(existing);
    }

    public async Task<ReportDefinitionVersionRecord?> ArchiveDefinitionVersionAsync(
        string organizationId,
        string reportKey,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.DefinitionVersions
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ReportKey == reportKey
                && item.Version == version, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(existing.Status, ReportDefinitionStatuses.Archived, StringComparison.Ordinal))
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return ToDefinitionRecord(existing);
        }

        if (!string.Equals(existing.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Only published report definition versions can be archived.",
                "report.version.immutable");
        }

        existing.Status = ReportDefinitionStatuses.Archived;
        existing.ArchivedAt = timestamp;
        existing.UpdatedAt = timestamp;
        var identity = await _context.Definitions
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ReportKey == reportKey, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            identity.UpdatedAt = timestamp;
            identity.ArchivedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToDefinitionRecord(existing);
    }

    public async Task<ReportDefinitionVersionRecord?> GetDefinitionVersionAsync(
        string organizationId,
        string reportKey,
        int version,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var entity = await _context.DefinitionVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ReportKey == reportKey
                && item.Version == version, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToDefinitionRecord(entity);
    }

    public async Task<IReadOnlyList<ReportDefinitionVersionRecord>> ListDefinitionVersionsAsync(
        string organizationId,
        string? reportKey = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        if (reportKey is not null)
        {
            ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        }

        var query = _context.DefinitionVersions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (reportKey is not null)
        {
            query = query.Where(item => item.ReportKey == reportKey);
        }

        var rows = await query
            .OrderBy(item => item.ReportKey)
            .ThenByDescending(item => item.Version)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToDefinitionRecord).ToArray();
    }

    public async Task<ReportTemplateVersionRecord> CreateTemplateDraftAsync(
        ReportTemplate template,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!string.Equals(template.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "New report template versions must start as drafts.",
                "report.status.invalid");
        }

        ReportTemplateValidator.Validate(template);
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.TemplateVersions.AsNoTracking()
            .AnyAsync(item => item.OrganizationId == template.OrganizationId
                && item.TemplateKey == template.TemplateKey
                && item.Version == template.Version, cancellationToken).ConfigureAwait(false);
        if (existing)
        {
            throw new ReportingConflictException(
                $"Report template '{template.TemplateKey}@{template.Version}' already exists.",
                "report.version.exists");
        }

        var identity = await _context.Templates
            .SingleOrDefaultAsync(item => item.OrganizationId == template.OrganizationId
                && item.TemplateKey == template.TemplateKey, cancellationToken).ConfigureAwait(false);
        if (identity is null)
        {
            _context.Templates.Add(new ReportTemplateEntity
            {
                OrganizationId = template.OrganizationId,
                TemplateKey = template.TemplateKey,
                CreatedAt = timestamp,
                UpdatedAt = timestamp,
                ArchivedAt = null,
            });
        }
        else
        {
            identity.UpdatedAt = timestamp;
            identity.ArchivedAt = null;
        }

        var version = new ReportTemplateVersionEntity
        {
            OrganizationId = template.OrganizationId,
            TemplateKey = template.TemplateKey,
            Version = template.Version,
            Status = ReportDefinitionStatuses.Draft,
            TemplateJson = SerializeTemplate(template),
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
            PublishedAt = null,
            ArchivedAt = null,
        };
        _context.TemplateVersions.Add(version);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToTemplateRecord(version);
    }

    public async Task<ReportTemplateVersionRecord?> UpdateTemplateDraftAsync(
        ReportTemplate template,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!string.Equals(template.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Published report template versions are immutable.",
                "report.version.immutable");
        }

        ReportTemplateValidator.Validate(template);
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.TemplateVersions
            .SingleOrDefaultAsync(item => item.OrganizationId == template.OrganizationId
                && item.TemplateKey == template.TemplateKey
                && item.Version == template.Version, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (!string.Equals(existing.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal)
            || existing.PublishedAt is not null)
        {
            throw new ReportingConflictException(
                "Published report template versions are immutable.",
                "report.version.immutable");
        }

        existing.TemplateJson = SerializeTemplate(template);
        existing.UpdatedAt = timestamp;
        var identity = await _context.Templates
            .SingleOrDefaultAsync(item => item.OrganizationId == template.OrganizationId
                && item.TemplateKey == template.TemplateKey, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            identity.UpdatedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToTemplateRecord(existing);
    }

    public async Task<ReportTemplateVersionRecord?> PublishTemplateVersionAsync(
        string organizationId,
        string templateKey,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.TemplateVersions
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TemplateKey == templateKey
                && item.Version == version, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(existing.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal)
            && existing.PublishedAt is not null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return ToTemplateRecord(existing);
        }

        if (existing.PublishedAt is not null
            || !string.Equals(existing.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Archived report template versions cannot be published.",
                "report.version.immutable");
        }

        existing.Status = ReportDefinitionStatuses.Published;
        existing.PublishedAt = timestamp;
        existing.UpdatedAt = timestamp;
        var identity = await _context.Templates
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TemplateKey == templateKey, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            identity.UpdatedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToTemplateRecord(existing);
    }

    public async Task<ReportTemplateVersionRecord?> ArchiveTemplateVersionAsync(
        string organizationId,
        string templateKey,
        int version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await _context.TemplateVersions
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TemplateKey == templateKey
                && item.Version == version, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(existing.Status, ReportDefinitionStatuses.Archived, StringComparison.Ordinal))
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return ToTemplateRecord(existing);
        }

        if (!string.Equals(existing.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Only published report template versions can be archived.",
                "report.version.immutable");
        }

        existing.Status = ReportDefinitionStatuses.Archived;
        existing.ArchivedAt = timestamp;
        existing.UpdatedAt = timestamp;
        var identity = await _context.Templates
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TemplateKey == templateKey, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            identity.UpdatedAt = timestamp;
            identity.ArchivedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToTemplateRecord(existing);
    }

    public async Task<ReportTemplateVersionRecord?> GetTemplateVersionAsync(
        string organizationId,
        string templateKey,
        int version,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var entity = await _context.TemplateVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TemplateKey == templateKey
                && item.Version == version, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToTemplateRecord(entity);
    }

    public async Task<IReadOnlyList<ReportTemplateVersionRecord>> ListTemplateVersionsAsync(
        string organizationId,
        string? templateKey = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        if (templateKey is not null)
        {
            ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        }

        var query = _context.TemplateVersions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (templateKey is not null)
        {
            query = query.Where(item => item.TemplateKey == templateKey);
        }

        var rows = await query
            .OrderBy(item => item.TemplateKey)
            .ThenByDescending(item => item.Version)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToTemplateRecord).ToArray();
    }
}
