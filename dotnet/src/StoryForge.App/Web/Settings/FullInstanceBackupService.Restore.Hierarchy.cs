using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    /// <summary>
    /// Verifies the optional organization parent links in a restored app.db.
    /// The check runs even when no module rows reference an organization, and
    /// older archives whose organizations table has no parent column stay valid.
    /// </summary>
    private static void VerifyOrganizationHierarchy(string payload)
    {
        var appPath = Path.Combine(payload, "app.db");
        if (!File.Exists(appPath))
        {
            return;
        }

        var organizations = new Dictionary<string, (string? ParentId, string Status)>(
            StringComparer.Ordinal);
        using (var app = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = appPath,
                       Mode = SqliteOpenMode.ReadOnly,
                       Pooling = false,
                   }.ToString()))
        {
            app.Open();
            if (!TableExists(app, "organizations")
                || !ColumnExists(app, "organizations", "parent_organization_id"))
            {
                return;
            }

            using var command = app.CreateCommand();
            command.CommandText = """
                SELECT organization_id, parent_organization_id, status
                FROM organizations;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0))
                {
                    continue;
                }

                organizations[reader.GetString(0)] = (
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2));
            }
        }

        foreach (var (organizationId, organization) in organizations)
        {
            if (string.Equals(
                    organizationId,
                    OrganizationIds.LocalOrganization,
                    StringComparison.Ordinal)
                && organization.ParentId is not null)
            {
                throw new InvalidDataException(
                    "The restored local organization cannot have a parent.");
            }

            if (organization.ParentId is { } parentId)
            {
                if (string.Equals(parentId, organizationId, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "The restored organization hierarchy contains a self-parent.");
                }

                if (!organizations.TryGetValue(parentId, out var parent))
                {
                    throw new InvalidDataException(
                        "The restored organization hierarchy contains a missing parent organization.");
                }

                if (!string.Equals(organization.Status, "removed", StringComparison.Ordinal)
                    && string.Equals(parent.Status, "removed", StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "The restored organization hierarchy contains an active organization under a removed parent.");
                }
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? current = organizationId;
            var depth = 0;
            while (current is not null)
            {
                if (!seen.Add(current))
                {
                    throw new InvalidDataException(
                        "The restored organization hierarchy contains a cycle.");
                }

                if (!organizations.TryGetValue(current, out var node))
                {
                    throw new InvalidDataException(
                        "The restored organization hierarchy contains a missing parent organization.");
                }

                depth++;
                if (depth > 8)
                {
                    throw new InvalidDataException(
                        "The restored organization hierarchy exceeds the maximum depth of 8 organizations.");
                }

                current = node.ParentId;
            }
        }
    }
}
