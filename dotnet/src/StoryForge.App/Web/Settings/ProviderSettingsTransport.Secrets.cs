using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using InferencePlatform.Generated.Models;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Serialization.Json;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

internal sealed partial class ProviderSettingsTransport
{
    /// <summary>Stores or removes one calendar secret in the runtime managed vault.</summary>
    public Task<CalendarSecretStatusResponse> UpdateCalendarSecretAsync(
        string organizationId,
        string connectionId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/calendar/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret",
            payload,
            CalendarSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one calendar secret for host provider dispatch only.</summary>
    public Task<CalendarSecretValueResponse> ResolveCalendarSecretAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendWithContentAsync(
            HttpMethod.Post,
            $"/v1/admin/calendar/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret/resolve",
            null,
            CalendarSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Reads the non-secret state of one email connection secret.</summary>
    public Task<EmailSecretStatusResponse> GetEmailSecretStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendWithContentAsync(
            HttpMethod.Get,
            $"/v1/admin/email/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret",
            null,
            EmailSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Stores or removes one email connection secret in the managed vault.</summary>
    public Task<EmailSecretStatusResponse> UpdateEmailSecretAsync(
        string organizationId,
        string connectionId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/email/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret",
            payload,
            EmailSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one email secret for host provider dispatch only.</summary>
    public Task<EmailSecretValueResponse> ResolveEmailSecretAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendWithContentAsync(
            HttpMethod.Post,
            $"/v1/admin/email/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret/resolve",
            null,
            EmailSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Stores or removes one Operations integration secret in the managed vault.</summary>
    public Task<IntegrationSecretStatusResponse> UpdateIntegrationSecretAsync(
        string organizationId,
        string connectionId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/integrations/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret",
            payload,
            IntegrationSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one Operations integration secret for host dispatch only.</summary>
    public Task<IntegrationSecretValueResponse> ResolveIntegrationSecretAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendWithContentAsync(
            HttpMethod.Post,
            $"/v1/admin/integrations/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret/resolve",
            null,
            IntegrationSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Reads whether one platform webhook has a managed vault secret.</summary>
    public Task<WebhookSecretStatusResponse> GetWebhookSecretStatusAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken = default)
    {
        ValidateWebhookSecretTarget(kind, organizationId, webhookId);
        return SendWithContentAsync(
            HttpMethod.Get,
            WebhookSecretPath(kind, organizationId, webhookId),
            null,
            WebhookSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Stores, rotates or removes one platform webhook secret.</summary>
    public Task<WebhookSecretStatusResponse> UpdateWebhookSecretAsync(
        string kind,
        string organizationId,
        string webhookId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ValidateWebhookSecretTarget(kind, organizationId, webhookId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            WebhookSecretPath(kind, organizationId, webhookId),
            payload,
            WebhookSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one platform webhook secret for host signing or verification only.</summary>
    public Task<WebhookSecretValueResponse> ResolveWebhookSecretAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken = default)
    {
        ValidateWebhookSecretTarget(kind, organizationId, webhookId);
        return SendWithContentAsync(
            HttpMethod.Post,
            WebhookSecretPath(kind, organizationId, webhookId) + "/resolve",
            null,
            WebhookSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Reads whether one database connection has a managed vault secret.</summary>
    public Task<DatabaseSecretStatusResponse> GetDatabaseSecretStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ValidateDatabaseSecretTarget(organizationId, connectionId);
        return SendWithContentAsync(
            HttpMethod.Get,
            DatabaseSecretPath(organizationId, connectionId),
            null,
            DatabaseSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Stores, rotates or removes one database connection secret.</summary>
    public Task<DatabaseSecretStatusResponse> UpdateDatabaseSecretAsync(
        string organizationId,
        string connectionId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ValidateDatabaseSecretTarget(organizationId, connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            DatabaseSecretPath(organizationId, connectionId),
            payload,
            DatabaseSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one database secret for host connection dispatch only.</summary>
    public Task<DatabaseSecretValueResponse> ResolveDatabaseSecretAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ValidateDatabaseSecretTarget(organizationId, connectionId);
        return SendWithContentAsync(
            HttpMethod.Post,
            DatabaseSecretPath(organizationId, connectionId) + "/resolve",
            null,
            DatabaseSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    private static void ValidateDatabaseSecretTarget(
        string organizationId,
        string connectionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
    }

    private static string DatabaseSecretPath(string organizationId, string connectionId) =>
        $"/v1/admin/databases/connections/{Uri.EscapeDataString(organizationId)}/"
        + $"{Uri.EscapeDataString(connectionId)}/secret";

    private static void ValidateWebhookSecretTarget(
        string kind,
        string organizationId,
        string webhookId)
    {
        if (kind is not ("subscriptions" or "inbound"))
        {
            throw new ArgumentException(
                "The webhook secret kind must be 'subscriptions' or 'inbound'.",
                nameof(kind));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(webhookId);
    }

    private static string WebhookSecretPath(
        string kind,
        string organizationId,
        string webhookId) =>
        $"/v1/admin/webhooks/{Uri.EscapeDataString(kind)}/"
        + $"{Uri.EscapeDataString(organizationId)}/"
        + $"{Uri.EscapeDataString(webhookId)}/secret";
}
