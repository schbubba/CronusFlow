namespace CronusFlow.Core.Compatibility;

/// <summary>
/// Reads CronusFlow environment names first and falls back to the legacy
/// StoryForge prefix for existing installations and rollback.
/// </summary>
public static class BrandEnvironment
{
    public const string PrimaryPrefix = "CRONUSFLOW";
    public const string LegacyPrefix = "STORYFORGE";

    /// <summary>The legacy name for a CronusFlow environment variable, or null.</summary>
    public static string? LegacyName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return name.StartsWith(PrimaryPrefix, StringComparison.Ordinal)
            ? LegacyPrefix + name[PrimaryPrefix.Length..]
            : null;
    }

    /// <summary>
    /// Returns the CronusFlow environment value when set (including empty),
    /// otherwise the legacy StoryForge value when set.
    /// </summary>
    public static string? Get(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var value = Environment.GetEnvironmentVariable(name);
        if (value is not null)
        {
            return value;
        }

        var legacy = LegacyName(name);
        return legacy is null ? null : Environment.GetEnvironmentVariable(legacy);
    }
}
