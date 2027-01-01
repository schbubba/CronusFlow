using System.Net.Http.Headers;
using System.Text.Json;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed partial class GmailEmailProvider
{
    private async Task<JsonDocument> GetJsonAsync(
        string path,
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, path, accessToken);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var root = await EmailOAuthSupport.TryReadJsonAsync(response, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var failure = MapHttpFailure(response, root?.RootElement);
            root?.Dispose();
            throw new EmailOAuthException(failure.Code, failure.SafeMessage);
        }

        if (root is null)
        {
            throw new EmailOAuthException(
                "provider.invalid_response", "The Gmail API returned an invalid response.");
        }

        return root;
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, $"{ApiBase}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static EmailProviderFetchResult Failure(string code, string safeError, int uidValidity) =>
        new(false, code, safeError, uidValidity, [], [], null);

    private static (string Code, string SafeMessage, bool Retryable, TimeSpan? RetryAfter)
        MapHttpFailure(HttpResponseMessage response, JsonElement? responseBody)
    {
        var retryAfter = EmailOAuthSupport.ParseRetryAfter(response);
        var reason = responseBody is { } root
            ? EmailOAuthSupport.ReadErrorCode(root)
            : null;
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            return ("connection.auth_failed",
                "The Gmail credentials were rejected or expired.", false, null);
        }

        if (status == 429)
        {
            return ("provider.rate_limited",
                "The Gmail API rate limit or quota was reached.", true, retryAfter);
        }

        if (status == 403)
        {
            if (reason is not null && (reason.Contains("RateLimit", StringComparison.OrdinalIgnoreCase)
                || reason.Contains("Quota", StringComparison.OrdinalIgnoreCase)))
            {
                return ("provider.rate_limited",
                    "The Gmail API rate limit or quota was reached.", true, retryAfter);
            }

            if (reason is not null && reason.Contains("Scope", StringComparison.OrdinalIgnoreCase)
                || reason == "insufficientPermissions")
            {
                return ("email.oauth.scope-not-approved",
                    "Gmail denied the request because the approved scope is missing.", false, null);
            }

            return ("provider.permission_denied",
                "Gmail denied the request for this mailbox.", false, null);
        }

        if (status == 404)
        {
            return ("provider.not_found", "The Gmail resource was not found.", false, null);
        }

        if (status >= 500 || status == 408)
        {
            return ("provider.unavailable", "The Gmail API is temporarily unavailable.", true, retryAfter);
        }

        return ("provider.rejected", "Gmail rejected the request.", false, null);
    }
}
