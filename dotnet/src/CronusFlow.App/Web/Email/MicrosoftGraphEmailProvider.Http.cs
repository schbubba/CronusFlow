using System.Net.Http.Headers;
using System.Text.Json;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed partial class MicrosoftGraphEmailProvider
{
    private async Task<JsonDocument> GetJsonAsync(
        string url,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var target = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : $"{GraphBase}{url}";
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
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
                "provider.invalid_response", "Microsoft Graph returned an invalid response.");
        }

        return root;
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, $"{GraphBase}{path}");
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
                "The Microsoft Graph credentials were rejected or expired.", false, null);
        }

        if (status == 429)
        {
            return ("provider.rate_limited",
                "Microsoft Graph throttled the request; retry after the indicated delay.", true, retryAfter);
        }

        if (status == 403)
        {
            if (reason is not null && (reason.Contains("Authorization_RequestDenied",
                    StringComparison.OrdinalIgnoreCase)
                || reason.Contains("consent", StringComparison.OrdinalIgnoreCase)))
            {
                return ("provider.consent_required",
                    "Microsoft Graph requires tenant admin consent for the delegated scope.", false, null);
            }

            if (reason is not null && reason.Contains("scope", StringComparison.OrdinalIgnoreCase))
            {
                return ("email.oauth.scope-not-approved",
                    "Microsoft Graph denied the request because the approved delegated scope is missing.",
                    false, null);
            }

            return ("provider.permission_denied",
                "Microsoft Graph denied the request for this mailbox.", false, null);
        }

        if (status == 404)
        {
            return ("provider.not_found", "The Microsoft Graph resource was not found.", false, null);
        }

        if (status >= 500 || status == 408)
        {
            return ("provider.unavailable",
                "Microsoft Graph is temporarily unavailable.", true, retryAfter);
        }

        return ("provider.rejected", "Microsoft Graph rejected the request.", false, null);
    }
}
