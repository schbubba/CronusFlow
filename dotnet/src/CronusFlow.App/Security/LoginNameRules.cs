namespace CronusFlow.App.Security;

/// <summary>
/// One explicit login-name case rule shared by the SQLite schema, the SQLite
/// lookup and the SQL Server provider. SQLite keeps its existing NOCASE
/// behavior; SQL Server uses CI_AS_SC on user_logins.login_name only.
/// </summary>
internal static class LoginNameRules
{
    public const string SqliteCollation = "NOCASE";

    public const string SqlServerCollation = "Latin1_General_100_CI_AS_SC";
}
