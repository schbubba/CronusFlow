namespace CronusFlow.Email;

/// <summary>
/// Canonical non-secret vault references for email connection secrets. Secret
/// values live only in the managed vault and transient host memory.
/// </summary>
public static class EmailSecretReferences
{
    public const string Prefix = "vault://email/";
    public const int MaxSegmentLength = 128;

    public static string ForConnection(string organizationId, string connectionId) =>
        $"{Prefix}{RequireSegment(organizationId, "organizationId")}/{RequireSegment(connectionId, "connectionId")}";

    public static bool TryParse(
        string? reference,
        out string organizationId,
        out string connectionId)
    {
        organizationId = string.Empty;
        connectionId = string.Empty;
        if (string.IsNullOrWhiteSpace(reference)
            || !reference.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = reference[Prefix.Length..].Split('/');
        if (parts.Length != 2 || !IsSafeSegment(parts[0]) || !IsSafeSegment(parts[1]))
        {
            return false;
        }

        organizationId = parts[0];
        connectionId = parts[1];
        return true;
    }

    public static bool IsValidForConnection(
        string? reference,
        string organizationId,
        string connectionId) =>
        TryParse(reference, out var org, out var id)
        && string.Equals(org, organizationId, StringComparison.Ordinal)
        && string.Equals(id, connectionId, StringComparison.Ordinal);

    public static bool IsSafeSegment(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= MaxSegmentLength
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '_' or '-' or '.' or ':');

    private static string RequireSegment(string? value, string parameter) =>
        IsSafeSegment(value)
            ? value!
            : throw new EmailValidationException($"{parameter} must be a bounded safe identifier.");
}
