using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Organization;

namespace CronusFlow.App.Security;

internal sealed partial class SecurityStore
{
    public OrganizationRecord? GetOrganization(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return FindOrganization(connection, organizationId);
        }
    }

    public IReadOnlyList<OrganizationRecord> ListOrganizations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, name, description, owner_user_id, status, created_at,
                    updated_at, parent_organization_id
                FROM organizations ORDER BY created_at, organization_id;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<OrganizationRecord>();
            while (reader.Read())
            {
                rows.Add(ReadOrganization(reader));
            }

            return rows;
        }
    }

    public OrganizationRecord CreateOrganization(string name, string? description, string ownerUserId)
    {
        var cleanName = name.Trim();
        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        var organizationId = $"org_{Guid.NewGuid():N}";
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        OrganizationRecord created;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO organizations (
                        organization_id, name, description, owner_user_id, status, created_at,
                        updated_at, parent_organization_id)
                    VALUES ($id, $name, $description, $owner, 'active', $now, $now, NULL);
                    """;
                Add(insert, "$id", organizationId);
                Add(insert, "$name", cleanName);
                Add(insert, "$description", cleanDescription);
                Add(insert, "$owner", ownerUserId);
                Add(insert, "$now", now);
                insert.ExecuteNonQuery();
            }

            EnsureOwnerAssignment(connection, transaction, organizationId, ownerUserId, now);
            transaction.Commit();
            created = new OrganizationRecord(
                organizationId,
                cleanName,
                cleanDescription,
                ownerUserId,
                "active",
                nowValue,
                nowValue,
                null);
        }

        NotifyOrganizationProjection(created.OrganizationId, created, OrganizationSyncEventTypes.Profile);
        return created;
    }

    public IReadOnlyList<OrganizationRecord> ListChildOrganizations(string parentOrganizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, name, description, owner_user_id, status, created_at,
                    updated_at, parent_organization_id
                FROM organizations
                WHERE parent_organization_id = $parent AND status != 'removed'
                ORDER BY name, organization_id;
                """;
            Add(command, "$parent", parentOrganizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<OrganizationRecord>();
            while (reader.Read())
            {
                rows.Add(ReadOrganization(reader));
            }

            return rows;
        }
    }

    public OrganizationRecord? SetOrganizationParent(
        string organizationId,
        string parentOrganizationId) =>
        SetOrganizationParentChange(organizationId, parentOrganizationId)?.Organization;

    public OrganizationParentChange? SetOrganizationParentChange(
        string organizationId,
        string parentOrganizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentOrganizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var hierarchy = ReadOrganizationHierarchy(connection, transaction);
            if (!hierarchy.TryGetValue(organizationId, out var child))
            {
                return null;
            }

            if (string.Equals(organizationId, parentOrganizationId, StringComparison.Ordinal))
            {
                throw new ArgumentException("An organization cannot be its own parent.");
            }

            if (string.Equals(
                    organizationId,
                    OrganizationIds.LocalOrganization,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException("The local organization cannot have a parent.");
            }

            if (!string.Equals(child.Status, "active", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Only active organizations can set or move a parent.");
            }

            if (!hierarchy.TryGetValue(parentOrganizationId, out var parent)
                || !string.Equals(parent.Status, "active", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The proposed parent organization must be active.");
            }

            var parentChain = ReadParentChain(hierarchy, parentOrganizationId, organizationId);
            var subtreeHeight = ReadSubtreeHeight(hierarchy, organizationId);
            if (parentChain.Count + subtreeHeight > 8)
            {
                throw new InvalidOperationException(
                    "The parent change would exceed the maximum organization hierarchy depth of 8.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organizations
                    SET parent_organization_id = $parent, updated_at = $updated
                    WHERE organization_id = $id AND status = 'active';
                    """;
                Add(update, "$parent", parentOrganizationId);
                Add(update, "$updated", Timestamp(DateTimeOffset.UtcNow));
                Add(update, "$id", organizationId);
                if (update.ExecuteNonQuery() == 0)
                {
                    return null;
                }
            }

            transaction.Commit();
            var updated = FindOrganization(connection, organizationId)!;
            return new OrganizationParentChange(
                updated,
                child.ParentOrganizationId,
                Changed: true);
        }
    }

    public OrganizationRecord? ClearOrganizationParent(string organizationId) =>
        ClearOrganizationParentChange(organizationId)?.Organization;

    public OrganizationParentChange? ClearOrganizationParentChange(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction);
            if (organization is null)
            {
                return null;
            }

            if (string.Equals(organization.Status, "removed", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "A removed organization cannot change its parent.");
            }

            if (organization.ParentOrganizationId is null)
            {
                transaction.Commit();
                return new OrganizationParentChange(
                    organization,
                    PreviousParentOrganizationId: null,
                    Changed: false);
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organizations
                    SET parent_organization_id = NULL, updated_at = $updated
                    WHERE organization_id = $id AND status != 'removed';
                    """;
                Add(update, "$updated", Timestamp(DateTimeOffset.UtcNow));
                Add(update, "$id", organizationId);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            var updated = FindOrganization(connection, organizationId)!;
            return new OrganizationParentChange(
                updated,
                organization.ParentOrganizationId,
                Changed: true);
        }
    }

    public void RestoreOrganizationParent(string organizationId, string? parentOrganizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE organizations
                SET parent_organization_id = $parent, updated_at = $updated
                WHERE organization_id = $id;
                """;
            Add(command, "$parent", parentOrganizationId);
            Add(command, "$updated", Timestamp(DateTimeOffset.UtcNow));
            Add(command, "$id", organizationId);
            command.ExecuteNonQuery();
        }
    }

    private static Dictionary<string, (string? ParentOrganizationId, string Status)>
        ReadOrganizationHierarchy(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT organization_id, parent_organization_id, status FROM organizations;";
        using var reader = command.ExecuteReader();
        var hierarchy = new Dictionary<string, (string? ParentOrganizationId, string Status)>(
            StringComparer.Ordinal);
        while (reader.Read())
        {
            hierarchy[reader.GetString(0)] = (
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2));
        }

        return hierarchy;
    }

    private static List<string> ReadParentChain(
        Dictionary<string, (string? ParentOrganizationId, string Status)> hierarchy,
        string parentOrganizationId,
        string childOrganizationId)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? current = parentOrganizationId;
        while (current is not null)
        {
            if (string.Equals(current, childOrganizationId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The parent change would create a cycle.");
            }

            if (!seen.Add(current))
            {
                throw new InvalidOperationException("The organization hierarchy contains a cycle.");
            }

            if (!hierarchy.TryGetValue(current, out var row))
            {
                throw new InvalidOperationException(
                    "The proposed parent organization is not available.");
            }

            chain.Add(current);
            current = row.ParentOrganizationId;
        }

        return chain;
    }

    private static int ReadSubtreeHeight(
        Dictionary<string, (string? ParentOrganizationId, string Status)> hierarchy,
        string organizationId)
    {
        var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var pair in hierarchy)
        {
            if (pair.Value.ParentOrganizationId is not { } parentId)
            {
                continue;
            }

            if (!children.TryGetValue(parentId, out var list))
            {
                list = [];
                children[parentId] = list;
            }

            list.Add(pair.Key);
        }

        int Height(string id, HashSet<string> visiting)
        {
            if (!visiting.Add(id))
            {
                throw new InvalidOperationException("The organization hierarchy contains a cycle.");
            }

            var height = 1;
            if (children.TryGetValue(id, out var childIds))
            {
                foreach (var childId in childIds)
                {
                    height = Math.Max(height, 1 + Height(childId, visiting));
                }
            }

            visiting.Remove(id);
            return height;
        }

        return Height(organizationId, new HashSet<string>(StringComparer.Ordinal));
    }

    public OrganizationRecord? UpdateOrganization(
        string organizationId,
        string name,
        string? description)
    {
        var cleanName = name.Trim();
        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        var nowValue = DateTimeOffset.UtcNow;
        OrganizationRecord? updated;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE organizations
                SET name = $name, description = $description, updated_at = $updated
                WHERE organization_id = $id AND status != 'removed';
                """;
            Add(command, "$name", cleanName);
            Add(command, "$description", cleanDescription);
            Add(command, "$updated", Timestamp(nowValue));
            Add(command, "$id", organizationId);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            updated = FindOrganization(connection, organizationId);
        }

        if (updated is not null)
        {
            NotifyOrganizationProjection(updated.OrganizationId, updated, OrganizationSyncEventTypes.Profile);
        }

        return updated;
    }

    /// <summary>
    /// Applies a display_name/description projection from organization.db.
    /// Ownership, lifecycle status and permissions are never changed here.
    /// </summary>
    public bool ApplyOrganizationProfileProjection(
        string organizationId,
        string name,
        string? description,
        DateTimeOffset updatedAt)
    {
        var cleanName = name.Trim();
        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (cleanName.Length == 0)
        {
            throw new ArgumentException("displayName is required.", nameof(name));
        }

        if (cleanName.Length > OrganizationLimits.MaxDisplayNameLength
            || cleanName.Any(char.IsControl))
        {
            throw new ArgumentException("displayName is too long or contains control characters.", nameof(name));
        }

        if (cleanDescription is not null
            && (cleanDescription.Length > OrganizationLimits.MaxDescriptionLength
                || cleanDescription.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "description is too long or contains control characters.",
                nameof(description));
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            string? existingText;
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText =
                    "SELECT updated_at FROM organizations WHERE organization_id = $id;";
                Add(select, "$id", organizationId);
                existingText = select.ExecuteScalar() as string;
            }

            if (existingText is null)
            {
                transaction.Commit();
                return false;
            }

            DateTimeOffset existingUpdatedAt;
            try
            {
                existingUpdatedAt = DateTimeOffset.Parse(
                    existingText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind);
            }
            catch (FormatException exception)
            {
                throw new InvalidDataException(
                    "The security organization updated_at timestamp is invalid.",
                    exception);
            }

            if (existingUpdatedAt > updatedAt)
            {
                // A newer security profile already exists; converge through
                // the bridge fallback rather than overwrite it.
                transaction.Commit();
                return false;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE organizations
                SET name = $name, description = $description, updated_at = $updated
                WHERE organization_id = $id;
                """;
            Add(command, "$name", cleanName);
            Add(command, "$description", cleanDescription);
            Add(command, "$updated", Timestamp(updatedAt));
            Add(command, "$id", organizationId);
            var affected = command.ExecuteNonQuery() > 0;
            transaction.Commit();
            return affected;
        }
    }

    public IReadOnlyList<string> GetActiveOrganizationRoles(
        string organizationId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                principalType,
                principalId);
        }
    }

    public IReadOnlyList<RoleAssignmentRecord> GetActiveOrganizationAssignments(
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT a.assignment_id, a.organization_id, a.scope_type, a.scope_id,
                    a.principal_type, a.principal_id, a.role_id,
                    a.assigned_by_user_id, a.created_at, a.revoked_at
                FROM role_assignments a
                JOIN organizations o ON o.organization_id = a.organization_id
                WHERE a.scope_type = 'organization'
                  AND a.principal_type = $type
                  AND a.principal_id = $principal
                  AND a.revoked_at IS NULL
                  AND o.status = 'active';
                """;
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return ReadAssignments(command);
        }
    }

    public IReadOnlyList<RoleAssignmentRecord> GetAllActiveAssignmentsForPrincipal(
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT a.assignment_id, a.organization_id, a.scope_type, a.scope_id,
                    a.principal_type, a.principal_id, a.role_id, a.assigned_by_user_id,
                    a.created_at, a.revoked_at
                FROM role_assignments a
                JOIN organizations o ON o.organization_id = a.organization_id
                WHERE a.principal_type = $type
                  AND a.principal_id = $principal
                  AND a.revoked_at IS NULL
                  AND o.status = 'active';
                """;
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return ReadAssignments(command);
        }
    }

    public bool HasActiveOrganizationRole(
        string organizationId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM role_assignments
                WHERE organization_id = $org
                  AND scope_type = 'organization'
                  AND scope_id = $org
                  AND principal_type = $type
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(command, "$org", organizationId);
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }
    }

    public IReadOnlyList<string> AddOrganizationMemberRoles(
        string organizationId,
        string userId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText =
                    "SELECT COUNT(*) FROM users WHERE user_id = $id AND status = 'active';";
                Add(exists, "$id", userId);
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new KeyNotFoundException($"User '{userId}' was not found.");
                }
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            foreach (var role in roles)
            {
                InsertRoleAssignment(
                    connection,
                    transaction,
                    organizationId,
                    "organization",
                    organizationId,
                    RbacPrincipal.UserType,
                    userId,
                    role,
                    assignedByUserId,
                    now);
            }

            transaction.Commit();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                userId);
        }
    }

    public IReadOnlyList<string> SetOrganizationMemberRoles(
        string organizationId,
        string userId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText =
                    "SELECT COUNT(*) FROM users WHERE user_id = $id AND status = 'active';";
                Add(exists, "$id", userId);
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new KeyNotFoundException($"User '{userId}' was not found.");
                }
            }

            if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal)
                && !roles.Contains(RbacRoles.Owner, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    "Transfer organization ownership before changing the owner's role.");
            }

            ReplaceRoleAssignments(
                connection,
                transaction,
                organizationId,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                userId,
                roles,
                assignedByUserId);
            transaction.Commit();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                userId);
        }
    }

    public void RemoveOrganizationMember(string organizationId, string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Transfer organization ownership before removing the owner from the organization.");
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            using var revoke = connection.CreateCommand();
            revoke.Transaction = transaction;
            revoke.CommandText = """
                UPDATE role_assignments SET revoked_at = $now
                WHERE organization_id = $org
                  AND principal_type = 'user'
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(revoke, "$now", now);
            Add(revoke, "$org", organizationId);
            Add(revoke, "$principal", userId);
            revoke.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public IReadOnlyList<OrganizationMemberRecord> GetOrganizationMembers(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            var organization = FindOrganization(connection, organizationId);
            if (organization is null)
            {
                return [];
            }

            var assignments = new List<(string UserId, string Role)>();
            using (var read = connection.CreateCommand())
            {
                read.CommandText = """
                    SELECT principal_id, role_id FROM role_assignments
                    WHERE organization_id = $org
                      AND scope_type = 'organization'
                      AND scope_id = $org
                      AND principal_type = 'user'
                      AND revoked_at IS NULL
                    ORDER BY role_id;
                    """;
                Add(read, "$org", organizationId);
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    assignments.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            var rolesByUser = assignments
                .GroupBy(item => item.UserId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(item => item.Role).ToList(),
                    StringComparer.Ordinal);
            if (!rolesByUser.ContainsKey(organization.OwnerUserId))
            {
                rolesByUser[organization.OwnerUserId] = [RbacRoles.Owner];
            }
            else if (!rolesByUser[organization.OwnerUserId].Contains(RbacRoles.Owner, StringComparer.Ordinal))
            {
                rolesByUser[organization.OwnerUserId].Insert(0, RbacRoles.Owner);
            }

            var members = new List<OrganizationMemberRecord>();
            foreach (var (userId, roles) in rolesByUser)
            {
                var user = GetUser(userId);
                if (user is null)
                {
                    continue;
                }

                var login = FindLoginName(connection, userId);
                members.Add(new OrganizationMemberRecord(
                    organizationId,
                    userId,
                    user.DisplayName,
                    user.Status,
                    roles.OrderBy(RoleOrder).ToArray(),
                    string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal),
                    login));
            }

            return members
                .OrderByDescending(member => member.IsOwner)
                .ThenBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }
}
