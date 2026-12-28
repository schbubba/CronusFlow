using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

/// <summary>
/// SQLite file-path policy for operator-owned roots. It rejects traversal,
/// reparse escapes, internal host databases and non-regular files.
/// </summary>
internal sealed class DatabasePathPolicy
{
    private readonly DatabaseHostPolicy _policy;

    public DatabasePathPolicy(DatabaseHostPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _policy = policy;
    }

    public string ResolveSqlitePath(string organizationId, DatabaseConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.IsSqlite || string.IsNullOrWhiteSpace(config.TargetId)
            || string.IsNullOrWhiteSpace(config.File))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.PathBlocked,
                "A SQLite connection must select an approved target and relative file.");
        }

        DatabaseConnectionConfig.ValidateSqliteFileSyntax(config.File);
        var target = _policy.SqliteTargets.FirstOrDefault(item =>
            string.Equals(item.TargetId, config.TargetId, StringComparison.Ordinal)
            && string.Equals(item.OrganizationId, organizationId, StringComparison.Ordinal));
        if (target is null)
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.PathBlocked,
                "The SQLite target is not approved for this organization.");
        }

        var root = Path.GetFullPath(target.RootPath);
        if (HasReparsePointOnExistingPath(root))
        {
            throw Blocked("The approved SQLite root is not a regular directory.");
        }

        var candidate = Path.GetFullPath(
            Path.Combine(root, config.File.Replace('/', Path.DirectorySeparatorChar)));
        var relative = Path.GetRelativePath(root, candidate);
        if (relative.StartsWith("..", StringComparison.Ordinal)
            || Path.IsPathRooted(relative)
            || relative == ".")
        {
            throw Blocked("The SQLite file escapes its approved target.");
        }

        var current = root;
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (ExistsAsReparsePoint(current))
            {
                throw Blocked("The SQLite path contains a symbolic link or junction.");
            }
        }

        if (!File.Exists(candidate))
        {
            throw Blocked("The SQLite file does not exist under its approved target.");
        }

        var info = new FileInfo(candidate);
        if ((info.Attributes & FileAttributes.Directory) != 0
            || (info.Attributes & FileAttributes.ReparsePoint) != 0
            || info.Length == 0)
        {
            throw Blocked("The SQLite source must be a non-empty regular file.");
        }

        if (DatabaseConnectionConfig.InternalDatabaseNames.Contains(info.Name))
        {
            throw Blocked("StoryForge internal databases are not valid SQLite sources.");
        }

        return candidate;
    }

    private static bool HasReparsePointOnExistingPath(string path)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(current))
        {
            return true;
        }

        foreach (var segment in full[current.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (ExistsAsReparsePoint(current))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ExistsAsReparsePoint(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static DatabaseException Blocked(string message) =>
        new(400, DatabaseErrorCodes.PathBlocked, message);
}
