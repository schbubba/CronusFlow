using System.Text.Json;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailSecretStatusDto(
    bool SecretSet,
    bool RestartRequired,
    string? Warning);

internal sealed record EmailConnectionDto(
    string ConnectionId,
    string Name,
    string ProviderKind,
    string Status,
    JsonElement Config,
    IReadOnlyList<string> GrantedScopes,
    IReadOnlyList<string> Capabilities,
    string? AccountLabel,
    bool SecretSet,
    bool VaultAvailable,
    string? LastErrorCode,
    int Version,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset? LastVerifiedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

internal sealed record EmailConnectionListDto(IReadOnlyList<EmailConnectionDto> Items);

internal sealed record EmailGrantDto(
    string GrantId,
    string ConnectionId,
    string ProjectId,
    IReadOnlyList<string> Operations,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

internal sealed record EmailConnectionDetailDto(
    EmailConnectionDto Connection,
    IReadOnlyList<EmailGrantDto> Grants);

internal sealed record EmailOverviewDto(
    int ConnectionCount,
    int ActiveConnectionCount,
    int PendingConnectionCount,
    int DisabledConnectionCount,
    int RevokedConnectionCount,
    IReadOnlyDictionary<string, bool> Providers,
    bool CanRead,
    bool CanManage,
    DateTimeOffset GeneratedAt);

internal static class EmailDtoMapper
{
    public static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static IReadOnlyList<string> ParseArray(string json) =>
        JsonSerializer.Deserialize<string[]>(json) ?? [];

    public static EmailConnectionDto ToDto(
        EmailConnectionRecord record,
        bool secretSet,
        bool vaultAvailable) =>
        new(
            record.ConnectionId,
            record.Name,
            record.ProviderKind,
            record.Status,
            ParseJson(record.ConfigJson),
            ParseArray(record.GrantedScopesJson),
            ParseArray(record.CapabilitiesJson),
            record.AccountLabel,
            secretSet,
            vaultAvailable,
            record.LastErrorCode,
            record.Version,
            record.VerifiedAt,
            record.LastVerifiedAt,
            record.CreatedAt,
            record.UpdatedAt,
            record.RevokedAt);

    public static EmailGrantDto ToDto(EmailConnectionGrantRecord record) =>
        new(
            record.GrantId,
            record.ConnectionId,
            record.ProjectId,
            record.Operations,
            record.Status,
            record.Version,
            record.CreatedAt,
            record.UpdatedAt,
            record.RevokedAt);

    public static EmailSecretStatusDto ToStatus(EmailSecretVaultStatus status) =>
        new(status.SecretSet, status.RestartRequired, status.Warning);
}
