using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting.Data;

internal sealed partial class ReportingRepository
{
    internal async Task<ReportSnapshotRecord> SaveSnapshotAsync(
        string organizationId,
        string generationId,
        byte[] canonicalUtf8Json,
        string highestSensitivity,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        ArgumentNullException.ThrowIfNull(canonicalUtf8Json);
        if (canonicalUtf8Json.Length == 0)
        {
            throw new ReportingValidationException(
                "A canonical snapshot cannot be empty.", "report.snapshot.invalid");
        }

        if (canonicalUtf8Json.LongLength > _limits.MaxSnapshotBytes)
        {
            throw new ReportingValidationException(
                $"The canonical snapshot exceeds the {_limits.MaxSnapshotBytes} byte limit.",
                "report.limit.exceeded");
        }

        if (highestSensitivity == ReportSensitivities.Restricted)
        {
            throw new ReportingValidationException(
                "Restricted data cannot enter a reporting snapshot.",
                "report.field.not_allowed");
        }

        if (!ReportSensitivities.IsValid(highestSensitivity)
            || highestSensitivity == ReportSensitivities.Restricted)
        {
            throw new ReportingValidationException(
                "highestSensitivity is not a reporting sensitivity class.",
                "report.snapshot.invalid");
        }

        var hash = Hash(canonicalUtf8Json);
        var snapshotId = $"rs_{Guid.NewGuid():N}";
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            throw new ReportingNotFoundException(
                "Generation job was not found.", "report.generation.not_found");
        }

        if (ReportingGenerationJobStates.IsTerminal(job.State))
        {
            throw new ReportingConflictException(
                "A snapshot cannot be saved for a terminal generation job.",
                "report.snapshot.exists");
        }

        var existing = await _context.Snapshots.AsNoTracking()
            .AnyAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (existing)
        {
            throw new ReportingConflictException(
                "The generation job already has a snapshot.", "report.snapshot.exists");
        }

        var snapshot = new ReportSnapshotEntity
        {
            OrganizationId = organizationId,
            GenerationId = generationId,
            SnapshotId = snapshotId,
            SnapshotBytes = canonicalUtf8Json,
            ByteLength = canonicalUtf8Json.LongLength,
            Sha256 = hash,
            HighestSensitivity = highestSensitivity,
            CreatedAt = timestamp,
            ExpiresAt = null,
            DeletedAt = null,
            Expired = 0,
        };
        _context.Snapshots.Add(snapshot);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToSnapshotRecord(snapshot);
    }

    public async Task<ReportSnapshotRecord?> GetSnapshotMetadataAsync(
        string organizationId,
        string generationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var snapshot = await _context.Snapshots.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        return snapshot is null ? null : ToSnapshotRecord(snapshot);
    }

    public async Task<ReportSnapshotContentRecord?> GetSnapshotContentAsync(
        string organizationId,
        string generationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var snapshot = await _context.Snapshots.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return null;
        }

        var metadata = ToSnapshotRecord(snapshot);
        if (metadata.Expired
            || metadata.DeletedAt is not null
            || (metadata.ExpiresAt is not null && metadata.ExpiresAt <= now))
        {
            return null;
        }

        var bytes = snapshot.SnapshotBytes;
        if (bytes.LongLength != metadata.ByteLength
            || !string.Equals(Hash(bytes), metadata.Sha256, StringComparison.Ordinal))
        {
            throw new ReportingCorruptionException(
                "The stored reporting snapshot failed its integrity check.");
        }

        return new ReportSnapshotContentRecord(metadata, bytes);
    }

    internal async Task<ReportSnapshotCleanupResult> CleanupExpiredSnapshotsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var allSnapshots = await _context.Snapshots
            .Where(item => item.DeletedAt == null && item.ExpiresAt != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var expired = allSnapshots
            .Where(item => ParseTimestamp(item.ExpiresAt!) <= now)
            .ToList();
        var counts = expired
            .GroupBy(item => item.OrganizationId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (OrganizationId: group.Key, Count: (long)group.Count()))
            .ToArray();
        foreach (var snapshot in expired)
        {
            snapshot.SnapshotBytes = [];
            snapshot.DeletedAt = timestamp;
            snapshot.Expired = 1;
        }

        if (expired.Count > 0)
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            var expiredKeys = expired
                .Select(item => (item.OrganizationId, item.GenerationId))
                .ToHashSet();
            var jobs = await _context.GenerationJobs
                .Where(item => item.SnapshotExpired == 0)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var job in jobs)
            {
                if (!expiredKeys.Contains((job.OrganizationId, job.GenerationId))
                    || job.TerminalAt is null)
                {
                    continue;
                }

                job.SnapshotExpired = 1;
                job.UpdatedAt = timestamp;
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var (organizationId, count) in counts)
        {
            EnqueueOperationAudit(
                organizationId,
                "reporting_cleanup",
                "host",
                ReportingAuditEvents.CleanupCompleted,
                "cleanup",
                ReportingAuditContract.SuccessOutcome,
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["expiredSnapshots"] = count,
                    ["cutoffAt"] = timestamp,
                    ["outcome"] = ReportingAuditContract.SuccessOutcome,
                },
                now,
                seed: timestamp);
        }

        var state = await _context.CleanupState.SingleOrDefaultAsync(item => item.Id == 1, cancellationToken)
            .ConfigureAwait(false);
        if (state is null)
        {
            _context.CleanupState.Add(new ReportingCleanupStateEntity
            {
                Id = 1,
                LastCleanupAt = timestamp,
            });
        }
        else
        {
            state.LastCleanupAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return new ReportSnapshotCleanupResult(expired.Count);
    }

    internal async Task<ReportSourceReferenceRecord> AddSourceReferenceAsync(
        string organizationId,
        string generationId,
        ReportSourceReferenceInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        ArgumentNullException.ThrowIfNull(input);
        ReportingIdentifiers.Validate(input.SourceType, nameof(input.SourceType));
        var sourceId = RequireSafeText(input.SourceId, 256, nameof(input.SourceId));
        var version = input.SourceVersion is null
            ? null
            : ReportingIdentifiers.ValidateVersionToken(input.SourceVersion, nameof(input.SourceVersion));
        var hash = NormalizeSha256(input.SourceHash);
        var binding = input.BindingId is null
            ? null
            : ReportingIdentifiers.Validate(input.BindingId, nameof(input.BindingId));
        var referenceId = $"rr_{Guid.NewGuid():N}";
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs.AsNoTracking()
            .AnyAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (!job)
        {
            throw new ReportingNotFoundException(
                "Generation job was not found.", "report.generation.not_found");
        }

        var reference = new ReportSourceReferenceEntity
        {
            OrganizationId = organizationId,
            ReferenceId = referenceId,
            GenerationId = generationId,
            SourceType = input.SourceType,
            SourceId = sourceId,
            SourceVersion = version,
            SourceHash = hash,
            BindingId = binding,
            CreatedAt = timestamp,
        };
        _context.SourceReferences.Add(reference);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return new ReportSourceReferenceRecord(
            reference.ReferenceId,
            reference.OrganizationId,
            reference.GenerationId,
            reference.SourceType,
            reference.SourceId,
            reference.SourceVersion,
            reference.SourceHash,
            reference.BindingId,
            now);
    }

    internal async Task<IReadOnlyList<ReportSourceReferenceRecord>> ListSourceReferencesAsync(
        string organizationId,
        string generationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var rows = await _context.SourceReferences.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.ReferenceId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(item => new ReportSourceReferenceRecord(
            item.ReferenceId,
            item.OrganizationId,
            item.GenerationId,
            item.SourceType,
            item.SourceId,
            item.SourceVersion,
            item.SourceHash,
            item.BindingId,
            ParseTimestamp(item.CreatedAt))).ToArray();
    }

    private static ReportSnapshotRecord ToSnapshotRecord(ReportSnapshotEntity entity) =>
        new(
            entity.SnapshotId,
            entity.OrganizationId,
            entity.GenerationId,
            entity.Sha256,
            entity.ByteLength,
            entity.HighestSensitivity,
            ParseTimestamp(entity.CreatedAt),
            entity.ExpiresAt is null ? null : ParseTimestamp(entity.ExpiresAt),
            entity.DeletedAt is null ? null : ParseTimestamp(entity.DeletedAt),
            entity.Expired == 1);

    internal async Task<ReportBrandingRecord?> GetBrandingAsync(
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        var entity = await _context.Branding.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        ReportBranding branding;
        try
        {
            branding = JsonSerializer.Deserialize<ReportBranding>(entity.BrandingJson, Json)
                ?? throw new ReportingCorruptionException(
                    "Stored report branding is empty.", "report.branding.corrupt");
        }
        catch (JsonException exception)
        {
            throw new ReportingCorruptionException(
                "Stored report branding is not valid JSON.",
                "report.branding.corrupt",
                exception);
        }

        return new ReportBrandingRecord(branding, ParseTimestamp(entity.UpdatedAt));
    }

    internal async Task<ReportBrandingRecord> SetBrandingAsync(
        ReportBranding branding,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(branding);
        ReportBrandingValidator.Validate(branding);
        var timestamp = Timestamp(now)!;
        var serialized = JsonSerializer.Serialize(branding, Json);
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var entity = await _context.Branding
            .SingleOrDefaultAsync(item => item.OrganizationId == branding.OrganizationId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            _context.Branding.Add(new ReportBrandingEntity
            {
                OrganizationId = branding.OrganizationId,
                BrandingJson = serialized,
                UpdatedAt = timestamp,
            });
        }
        else
        {
            entity.BrandingJson = serialized;
            entity.UpdatedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return new ReportBrandingRecord(branding, now.ToUniversalTime());
    }

    internal async Task<ReportProjectTemplateOverrideRecord?> GetProjectTemplateOverrideAsync(
        string organizationId,
        string projectId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(projectId, nameof(projectId));
        var entity = await _context.ProjectTemplateOverrides.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ProjectId == projectId, cancellationToken).ConfigureAwait(false);
        return entity is null
            ? null
            : new ReportProjectTemplateOverrideRecord(
                entity.OrganizationId,
                entity.ProjectId,
                entity.TemplateKey,
                entity.TemplateVersion,
                ParseTimestamp(entity.UpdatedAt));
    }

    internal async Task<ReportProjectTemplateOverrideRecord> SetProjectTemplateOverrideAsync(
        string organizationId,
        string projectId,
        string templateKey,
        int templateVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(projectId, nameof(projectId));
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        ReportingIdentifiers.ValidateVersion(templateVersion, nameof(templateVersion));
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var template = await _context.TemplateVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TemplateKey == templateKey
                && item.Version == templateVersion, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(template?.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Project template overrides must reference a published organization template.",
                "report.project-template.not-found");
        }

        var entity = await _context.ProjectTemplateOverrides
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ProjectId == projectId, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            _context.ProjectTemplateOverrides.Add(new ReportProjectTemplateOverrideEntity
            {
                OrganizationId = organizationId,
                ProjectId = projectId,
                TemplateKey = templateKey,
                TemplateVersion = templateVersion,
                UpdatedAt = timestamp,
            });
        }
        else
        {
            entity.TemplateKey = templateKey;
            entity.TemplateVersion = templateVersion;
            entity.UpdatedAt = timestamp;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return new ReportProjectTemplateOverrideRecord(
            organizationId, projectId, templateKey, templateVersion, now.ToUniversalTime());
    }

    internal async Task<bool> ClearProjectTemplateOverrideAsync(
        string organizationId,
        string projectId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(projectId, nameof(projectId));
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var entity = await _context.ProjectTemplateOverrides
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.ProjectId == projectId, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return false;
        }

        _context.ProjectTemplateOverrides.Remove(entity);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task<IReadOnlyList<ReportGenerationAuditOutboxRecord>> ListPendingGenerationAuditsAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        RequireListLimit(limit);
        var rows = await _context.GenerationAuditOutbox.AsNoTracking()
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.OrganizationId)
            .ThenBy(item => item.EventId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(item => new ReportGenerationAuditOutboxRecord(
            item.OrganizationId,
            item.EventId,
            item.GenerationId,
            item.EventType,
            item.Action,
            item.Outcome,
            item.MetadataJson,
            ParseTimestamp(item.OccurredAt),
            ParseTimestamp(item.CreatedAt))).ToArray();
    }

    internal async Task<bool> DeleteGenerationAuditAsync(
        string organizationId,
        string eventId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireSafeText(eventId, 64, nameof(eventId));
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var entity = await _context.GenerationAuditOutbox
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.EventId == eventId, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return false;
        }

        _context.GenerationAuditOutbox.Remove(entity);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private void EnqueueGenerationAudit(
        string organizationId,
        string generationId,
        ReportGenerationAuditRequest request,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            request.EventType,
            organizationId,
            request.Action,
            "report_generation",
            generationId,
            request.Metadata));
        var timestamp = Timestamp(now)!;
        _context.GenerationAuditOutbox.Add(new ReportGenerationAuditOutboxEntity
        {
            OrganizationId = organizationId,
            EventId = AuditEventId(generationId, request.EventType),
            GenerationId = generationId,
            EventType = request.EventType,
            Action = request.Action,
            Outcome = request.Outcome,
            MetadataJson = normalized.GetRawText(),
            OccurredAt = timestamp,
            CreatedAt = timestamp,
        });
    }

    private static string AuditEventId(string generationId, string eventType)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"reporting-audit:{eventType}:{generationId}"));
        return "aud_" + Convert.ToHexString(digest).ToLowerInvariant()[..32];
    }
}
