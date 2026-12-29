using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    public PartyRecord CreateParty(
        string organizationId,
        string? displayName,
        string? kind,
        string? contactReference,
        string? linkedRecordId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var cleanName = RequirePartyName(displayName);
        var cleanKind = RequirePartyKind(kind);
        var cleanContact = OptionalPartyContact(contactReference);
        var cleanLinkedRecord = OptionalIdentifier(linkedRecordId, "linkedRecordId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            string? operationId = null;
            if (cleanLinkedRecord is not null)
            {
                var record = ReadRecordRow(context, organizationId, cleanLinkedRecord)
                    ?? throw new OperationsValidationException(
                        "linkedRecordId was not found in the organization.");
                operationId = record.OperationId;
            }

            var partyId = OperationsIds.NewParty();
            context.Parties.Add(new PartyEntity
            {
                PartyId = partyId,
                OrganizationId = organizationId,
                DisplayName = cleanName,
                Kind = cleanKind,
                ContactReference = cleanContact,
                LinkedRecordId = cleanLinkedRecord,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            InsertTimeline(
                context,
                organizationId,
                operationId,
                "party",
                partyId,
                "party.created",
                actor,
                "party.created",
                new Dictionary<string, object?> { ["kind"] = cleanKind },
                now);
            context.SaveChanges();
            transaction.Commit();
            return new PartyRecord(
                partyId,
                organizationId,
                cleanName,
                cleanKind,
                cleanContact,
                cleanLinkedRecord,
                now,
                now);
        }
    }

    public PartyRecord? GetParty(string organizationId, string partyId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(partyId, "partyId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return ReadPartyRow(context, organizationId, partyId);
        }
    }

    public IReadOnlyList<PartyRecord> ListParties(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.Parties.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderBy(item => item.DisplayName)
                .ThenBy(item => item.PartyId)
                .ToList()
                .Select(ReadParty)
                .ToArray();
        }
    }

    public PartyChangeResult? UpdateParty(
        string organizationId,
        string partyId,
        string? displayName,
        string? kind,
        string? contactReference,
        string? linkedRecordId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(partyId, "partyId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Parties.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.PartyId == partyId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadParty(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var changedFields = new List<string>();
            var name = current.DisplayName;
            if (displayName is not null)
            {
                var value = RequirePartyName(displayName);
                if (value != name)
                {
                    name = value;
                    changedFields.Add("displayName");
                }
            }

            var partyKind = current.Kind;
            if (kind is not null)
            {
                var value = RequirePartyKind(kind);
                if (value != partyKind)
                {
                    partyKind = value;
                    changedFields.Add("kind");
                }
            }

            var contact = current.ContactReference;
            if (contactReference is not null)
            {
                var value = OptionalPartyContact(contactReference);
                if (value != contact)
                {
                    contact = value;
                    changedFields.Add("contactReference");
                }
            }

            var linkedRecord = current.LinkedRecordId;
            string? operationId = null;
            if (linkedRecordId is not null)
            {
                var value = OptionalIdentifier(linkedRecordId, "linkedRecordId");
                if (value is not null)
                {
                    var record = ReadRecordRow(context, organizationId, value)
                        ?? throw new OperationsValidationException(
                            "linkedRecordId was not found in the organization.");
                    operationId = record.OperationId;
                }

                if (value != linkedRecord)
                {
                    linkedRecord = value;
                    changedFields.Add("linkedRecordId");
                }
            }

            if (operationId is null && linkedRecord is not null)
            {
                operationId = ReadRecordRow(context, organizationId, linkedRecord)?.OperationId;
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new PartyChangeResult(current, current, [], null, false);
            }

            entity.DisplayName = name;
            entity.Kind = partyKind;
            entity.ContactReference = contact;
            entity.LinkedRecordId = linkedRecord;
            entity.UpdatedAt = Timestamp(now);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "party",
                partyId,
                "party.updated",
                actor,
                "party.updated",
                new Dictionary<string, object?> { ["changedFields"] = changedFields },
                now);
            context.SaveChanges();
            transaction.Commit();
            var updated = current with
            {
                DisplayName = name,
                Kind = partyKind,
                ContactReference = contact,
                LinkedRecordId = linkedRecord,
                UpdatedAt = now,
            };
            return new PartyChangeResult(current, updated, changedFields, timelineId, true);
        }
    }

    private static PartyRecord? ReadPartyRow(
        OperationsDbContext context,
        string organizationId,
        string partyId)
    {
        var entity = context.Parties.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.PartyId == partyId);
        return entity is null ? null : ReadParty(entity);
    }

    private static PartyRecord ReadParty(PartyEntity entity) =>
        new(
            entity.PartyId!,
            entity.OrganizationId,
            entity.DisplayName,
            entity.Kind,
            entity.ContactReference,
            entity.LinkedRecordId,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));

    private static string RequirePartyName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 200 || name.Contains('\0'))
        {
            throw new OperationsValidationException(
                "displayName is required and must be at most 200 characters.");
        }

        return name;
    }

    private static string RequirePartyKind(string? value)
    {
        var kind = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!PartyKinds.IsValid(kind))
        {
            throw new OperationsValidationException("kind must be person or organization.");
        }

        return kind;
    }

    private static string? OptionalPartyContact(string? value)
    {
        var contact = value?.Trim();
        if (string.IsNullOrEmpty(contact))
        {
            return null;
        }

        if (contact.Length > 256 || contact.Contains('\0'))
        {
            throw new OperationsValidationException(
                "contactReference must be at most 256 characters.");
        }

        return contact;
    }
}
