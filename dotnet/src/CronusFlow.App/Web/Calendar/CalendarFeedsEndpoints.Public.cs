using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Audit;

namespace CronusFlow.App.Web.Calendar;

internal static partial class CalendarFeedsEndpoints
{
    private static void MapPublicFeed(
        WebApplication app,
        ICalendarStore store,
        CalendarAuditRecorder audit,
        CalendarFeedService feeds,
        CalendarFeedRateLimiter limiter)
    {
        app.MapGet("/calendar/feeds/{token}.ics", (string token, HttpContext context) =>
        {
            // Outside loopback development, capability URLs require HTTPS.
            if (!context.Request.IsHttps && !IsLoopbackHost(context.Request.Host.Host))
            {
                return CalendarProblems.NotFound(context, "calendar.feed.not-found");
            }

            var now = DateTimeOffset.UtcNow;
            var addressKey = "addr:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            if (!limiter.TryConsume(addressKey, now, out var addressRetry))
            {
                return RateLimited(context, addressRetry);
            }

            var resolution = feeds.ResolveToken(token);
            if (resolution.Outcome == CalendarFeedAccessOutcome.PermissionLost
                && resolution.Feed is not null)
            {
                RevokePermissionLostFeed(
                    store,
                    audit,
                    resolution,
                    token,
                    now);
                return CalendarProblems.NotFound(context, "calendar.feed.not-found");
            }

            if (resolution.Outcome != CalendarFeedAccessOutcome.Allowed
                || resolution.Feed is null
                || resolution.Calendar is null)
            {
                return CalendarProblems.NotFound(context, "calendar.feed.not-found");
            }

            if (CalendarFeedTokens.TryParse(token, out var selector, out _)
                && !limiter.TryConsume("token:" + selector, now, out var tokenRetry))
            {
                return RateLimited(context, tokenRetry);
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var fieldSelection = CalendarFeedFields.ParseStored(
                    resolution.Feed.FieldSelectionJson);
                var publication = feeds.Render(
                    resolution.Feed,
                    resolution.Calendar,
                    fieldSelection,
                    now);
                SetFeedHeaders(context, resolution.Feed, publication);
                var ifNoneMatch = context.Request.Headers.IfNoneMatch.ToString();
                if (!string.IsNullOrWhiteSpace(ifNoneMatch))
                {
                    if (MatchesIfNoneMatch(ifNoneMatch, publication.ETag))
                    {
                        return Results.StatusCode(StatusCodes.Status304NotModified);
                    }
                }
                else if (IsNotModifiedSince(context, publication.LastModified))
                {
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                }

                return Results.Bytes(
                    publication.Content,
                    "text/calendar; charset=utf-8");
            });
        });
    }

    private static IResult RateLimited(HttpContext context, int retryAfterSeconds)
    {
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        return CalendarProblems.Create(
            context,
            StatusCodes.Status429TooManyRequests,
            "calendar.feed.rate-limited",
            "Too many requests",
            "Too many feed requests. Try again later.");
    }

    private static void RevokePermissionLostFeed(
        ICalendarStore store,
        CalendarAuditRecorder audit,
        CalendarFeedAccessResult resolution,
        string? token,
        DateTimeOffset now)
    {
        var feed = resolution.Feed!;
        try
        {
            audit.RecordMandatoryBackground(
                new CalendarAuditEvent(
                    CalendarAuditEvents.FeedRevoked,
                    feed.OrganizationId,
                    "revoke",
                    "calendar_feed",
                    feed.FeedId,
                    new Dictionary<string, object?>
                    {
                        ["feedId"] = feed.FeedId,
                        ["reasonCode"] = resolution.RevocationReason ?? "permission_lost",
                    }),
                actorServiceIdentityId: null,
                requestId: "feed-permission-loss");
        }
        catch (AuditUnavailableException)
        {
            // Keep the feed unservable even when audit cannot record the revoke.
            return;
        }
        catch (CalendarAuditValidationException)
        {
            return;
        }

        try
        {
            store.RevokeFeed(feed.OrganizationId, feed.FeedId, feed.Version, now);
        }
        catch (CalendarConflictException)
        {
            // Another request already changed or revoked the feed.
        }
        catch (CalendarNotFoundException)
        {
        }
    }

    private static void SetFeedHeaders(
        HttpContext context,
        CalendarFeedRecord feed,
        CalendarFeedPublication publication)
    {
        context.Response.Headers.ContentDisposition =
            $"inline; filename=\"cronusflow-{feed.FeedId}.ics\"";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Cache-Control"] = "private, max-age=300";
        context.Response.Headers.ETag = publication.ETag;
        context.Response.Headers.LastModified = CalendarFeedService.FormatHttpDate(
            publication.LastModified);
        context.Response.Headers["X-Robots-Tag"] = "noindex";
        if (publication.Truncated)
        {
            context.Response.Headers["X-STORYFORGE-TRUNCATED"] = "true";
        }
    }

    private static bool MatchesIfNoneMatch(string header, string etag)
    {
        foreach (var raw in header.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var value = raw.Trim();
            if (value.StartsWith("W/", StringComparison.Ordinal))
            {
                value = value[2..].Trim();
            }

            if (value == "*" || string.Equals(value, etag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNotModifiedSince(
        HttpContext context,
        DateTimeOffset lastModified)
    {
        var header = context.Request.Headers.IfModifiedSince.ToString();
        if (string.IsNullOrWhiteSpace(header)
            || !DateTimeOffset.TryParse(
                header,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var since))
        {
            return false;
        }

        return lastModified.ToUnixTimeSeconds() <= since.ToUnixTimeSeconds();
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
        || string.Equals(host, "::1", StringComparison.Ordinal)
        || string.Equals(host, "[::1]", StringComparison.Ordinal);
}
