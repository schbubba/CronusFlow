using System.Net;
using System.Text;
using System.Text.Json;
using CronusFlow.App.Web.Email;
using CronusFlow.Email;

namespace CronusFlow.Tests;

public sealed class EmailOAuthProviderTests
{
    private const string Org = "org_oauth_provider";
    private const string ConnectionId = "emc_oauth_provider";
    private const string GmailSendScope = "https://www.googleapis.com/auth/gmail.send";
    private const string GmailReadScope = "https://www.googleapis.com/auth/gmail.readonly";

    [Fact]
    public async Task Gmail_send_uses_messages_send_records_ids_and_keeps_tokens_out_of_results()
    {
        var options = GmailOptions();
        var secret = Secret(
            EmailProviderKinds.Gmail,
            "gmail-access-sentinel",
            scopes: EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail));
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, body) =>
        {
            if (request.Method == HttpMethod.Post
                && request.RequestUri!.AbsolutePath.EndsWith("/messages/send", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new { id = "gmail-message-1", threadId = "gmail-thread-1" });
            }

            throw new InvalidOperationException("Unexpected Gmail request: " + request.RequestUri);
        }, requests);
        var provider = new GmailEmailProvider(options, new HttpClient(handler), clientSecret: "client-secret");
        var beforeHandoff = 0;
        var marker = EmailIds.NewSentMarker();
        var result = await provider.SendAsync(
            SendRequest(EmailProviderKinds.Gmail, secret, "gmail@example.com", marker, () =>
            {
                beforeHandoff++;
                return Task.CompletedTask;
            }),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.Equal(EmailProviderSendOutcome.Accepted, result.Outcome);
        Assert.Equal("gmail-message-1", result.ProviderMessageId);
        Assert.Equal("gmail-thread-1", result.ProviderThreadId);
        Assert.NotNull(result.RfcMessageId);
        Assert.Equal(1, beforeHandoff);
        Assert.DoesNotContain("gmail-access-sentinel", result.ToString(), StringComparison.Ordinal);
        var send = requests.Single();
        Assert.Equal("Bearer gmail-access-sentinel", send.Authorization);
        using var body = JsonDocument.Parse(send.Body!);
        var raw = body.RootElement.GetProperty("raw").GetString()!;
        var mime = Encoding.UTF8.GetString(DecodeBase64Url(raw));
        Assert.Contains("Subject:", mime, StringComparison.Ordinal);
        Assert.Contains("From: gmail@example.com", mime, StringComparison.Ordinal);
        Assert.Contains($"X-StoryForge-Sent-Marker: {marker}", mime, StringComparison.Ordinal);
        Assert.DoesNotContain("gmail-client-secret", send.Body!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gmail_send_rejects_missing_mailbox_identity_before_handoff()
    {
        var options = GmailOptions();
        var secret = Secret(
            EmailProviderKinds.Gmail,
            "gmail-access-sentinel",
            scopes: EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail));
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
            throw new InvalidOperationException("No Gmail request is allowed: " + request.RequestUri), requests);
        var provider = new GmailEmailProvider(options, new HttpClient(handler), clientSecret: "client-secret");
        var beforeHandoff = 0;
        var result = await provider.SendAsync(
            SendRequest(EmailProviderKinds.Gmail, secret, "",
                EmailIds.NewSentMarker(), () =>
                {
                    beforeHandoff++;
                    return Task.CompletedTask;
                }),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.Equal(EmailProviderSendOutcome.PreHandoffFailed, result.Outcome);
        Assert.Equal("provider.identity_unavailable", result.ErrorCode);
        Assert.Equal(0, beforeHandoff);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Gmail_fetch_gates_inbound_scope_and_rejects_oversize_and_attachments_before_body_download()
    {
        var disabled = GmailOptions();
        var providerDisabled = new GmailEmailProvider(
            disabled,
            new HttpClient(new FakeHttpHandler((_, _) => throw new InvalidOperationException(), [])),
            clientSecret: "client-secret");
        var denied = await providerDisabled.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "token",
                scopes: [GmailSendScope]), "INBOX"),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.False(denied.Success);
        Assert.Equal("email.oauth.scope-not-approved", denied.ErrorCode);

        var options = GmailOptions(inbound: true);
        var scopes = EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail);
        Assert.Contains(GmailReadScope, scopes);
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path.EndsWith("/users/me/messages", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    historyId = "500",
                    messages = new[] { new { id = "m1" }, new { id = "m2" }, new { id = "m3" } },
                });
            }

            if (path.EndsWith("/users/me/profile", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new { emailAddress = "gmail@example.com", historyId = "500" });
            }

            if (path.EndsWith("/users/me/messages/m1", StringComparison.Ordinal)
                && query.Contains("format=metadata", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    id = "m1",
                    sizeEstimate = 120,
                    payload = new
                    {
                        mimeType = "multipart/alternative",
                        parts = new object[]
                        {
                            new { mimeType = "text/plain" },
                            new { mimeType = "text/html" },
                        },
                    },
                });
            }

            if (path.EndsWith("/users/me/messages/m1", StringComparison.Ordinal)
                && query.Contains("format=full", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    id = "m1",
                    threadId = "t1",
                    payload = new
                    {
                        mimeType = "multipart/alternative",
                        headers = new object[]
                        {
                            new { name = "Received", value = "from mail.example by mx.example with esmtps id 1" },
                            new { name = "From", value = "Alice <alice@example.com>" },
                            new { name = "Subject", value = "Inbound hello" },
                            new { name = "Message-ID", value = "<inbound-m1@example.com>" },
                            new { name = "Authentication-Results", value = "mx.example; spf=pass; dkim=pass; header.d=example.com; header.from=example.com; dmarc=pass" },
                            new { name = "X-StoryForge-Sent-Marker", value = "sf-marker-1" },
                        },
                        parts = new object[]
                        {
                            new
                            {
                                mimeType = "text/plain",
                                body = new { data = Base64Url("Hello Gmail body") },
                            },
                            new
                            {
                                mimeType = "text/html",
                                body = new { data = Base64Url("<p>ignored</p>") },
                            },
                        },
                    },
                });
            }

            if (path.EndsWith("/users/me/messages/m2", StringComparison.Ordinal)
                && query.Contains("format=metadata", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    id = "m2",
                    sizeEstimate = 2 * 1024 * 1024,
                    payload = new { mimeType = "text/plain" },
                });
            }

            if (path.EndsWith("/users/me/messages/m3", StringComparison.Ordinal)
                && query.Contains("format=metadata", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    id = "m3",
                    sizeEstimate = 200,
                    payload = new
                    {
                        mimeType = "multipart/mixed",
                        parts = new object[]
                        {
                            new { mimeType = "text/plain", filename = "" },
                            new { mimeType = "application/pdf", filename = "invoice.pdf" },
                        },
                    },
                });
            }

            if (path.Contains("/attachments/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Gmail attachment bytes must never be downloaded.");
            }

            throw new InvalidOperationException(
                "Unexpected full/message request: " + request.RequestUri);
        }, requests);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var fetch = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX"),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(fetch.Success, fetch.ErrorCode + ": " + fetch.SafeError);
        Assert.Single(fetch.Messages);
        var message = fetch.Messages[0];
        Assert.Equal("gmail:m1", message.CanonicalId);
        Assert.Equal("m1", message.ProviderMessageId);
        Assert.Equal("t1", message.ProviderThreadId);
        Assert.Equal("Hello Gmail body", message.TextBody);
        Assert.Equal("alice@example.com", message.SenderAddress);
        Assert.Equal("pass", message.SenderAuthResult);
        Assert.True(message.HasCronusFlowSentMarker);
        Assert.Contains(fetch.Rejected, item => item.CanonicalId == "gmail:m2"
            && item.ReasonCode == "email.fetch.oversize");
        Assert.Contains(fetch.Rejected, item => item.CanonicalId == "gmail:m3"
            && item.ReasonCode == "email.fetch.attachments_not_allowed");
        Assert.Contains("\"historyId\":\"500\"", fetch.NextCursorJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(requests, request =>
            request.Uri.Contains("/messages/m2", StringComparison.Ordinal)
            && request.Uri.Contains("format=full", StringComparison.Ordinal));
        Assert.DoesNotContain(requests, request =>
            request.Uri.Contains("/messages/m3", StringComparison.Ordinal)
            && request.Uri.Contains("format=full", StringComparison.Ordinal));
        _ = provider;
    }

    [Fact]
    public async Task Gmail_fetch_resumes_history_page_token_and_only_advances_after_last_page()
    {
        var options = GmailOptions(inbound: true);
        var scopes = EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail);
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path.EndsWith("/users/me/history", StringComparison.Ordinal))
            {
                Assert.Contains("startHistoryId=100", query, StringComparison.Ordinal);
                if (!query.Contains("pageToken=", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, new
                    {
                        historyId = "200",
                        nextPageToken = "history-page-2",
                        history = new[]
                        {
                            new
                            {
                                messagesAdded = new[] { new { message = new { id = "m1" } } },
                            },
                        },
                    });
                }

                Assert.Contains("pageToken=history-page-2", query, StringComparison.Ordinal);
                return Json(HttpStatusCode.OK, new
                {
                    historyId = "250",
                    history = new[]
                    {
                        new
                        {
                            messagesAdded = new[] { new { message = new { id = "m2" } } },
                        },
                    },
                });
            }

            var messageResponse = TryGmailMessage(request, "m1") ?? TryGmailMessage(request, "m2");
            if (messageResponse is not null)
            {
                return messageResponse;
            }

            throw new InvalidOperationException("Unexpected Gmail request: " + request.RequestUri);
        }, requests);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var first = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX",
                cursorJson: """{"historyId":"100"}"""),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(first.Success, first.ErrorCode + ": " + first.SafeError);
        Assert.Single(first.Messages);
        Assert.Equal("gmail:m1", first.Messages[0].CanonicalId);
        using (var firstCursor = JsonDocument.Parse(first.NextCursorJson!))
        {
            Assert.Equal("100", firstCursor.RootElement.GetProperty("historyId").GetString());
            Assert.Equal("history-page-2", firstCursor.RootElement.GetProperty("pageToken").GetString());
            Assert.Equal("200", firstCursor.RootElement.GetProperty("pendingHistoryId").GetString());
        }

        var second = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX",
                cursorJson: first.NextCursorJson),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(second.Success, second.ErrorCode + ": " + second.SafeError);
        Assert.Single(second.Messages);
        Assert.Equal("gmail:m2", second.Messages[0].CanonicalId);
        using (var secondCursor = JsonDocument.Parse(second.NextCursorJson!))
        {
            Assert.Equal("250", secondCursor.RootElement.GetProperty("historyId").GetString());
            Assert.False(secondCursor.RootElement.TryGetProperty("pageToken", out _));
            Assert.False(secondCursor.RootElement.TryGetProperty("pendingIds", out _));
        }

        Assert.Equal(2, requests.Count(request =>
            request.Uri.Contains("/users/me/history", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Gmail_fetch_keeps_history_ids_over_poll_cap_and_advances_after_remaining_are_fetched()
    {
        var options = GmailOptions(inbound: true);
        var scopes = EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail);
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/users/me/history", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    historyId = "300",
                    history = new[]
                    {
                        new
                        {
                            messagesAdded = new[]
                            {
                                new { message = new { id = "m1" } },
                                new { message = new { id = "m2" } },
                                new { message = new { id = "m3" } },
                            },
                        },
                    },
                });
            }

            var messageResponse = TryGmailMessage(request, "m1")
                ?? TryGmailMessage(request, "m2")
                ?? TryGmailMessage(request, "m3");
            if (messageResponse is not null)
            {
                return messageResponse;
            }

            throw new InvalidOperationException("Unexpected Gmail request: " + request.RequestUri);
        }, requests);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var first = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX",
                maxMessages: 2, cursorJson: """{"historyId":"100"}"""),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(first.Success, first.ErrorCode + ": " + first.SafeError);
        Assert.Equal(new[] { "gmail:m1", "gmail:m2" }, first.Messages.Select(m => m.CanonicalId).ToArray());
        using (var firstCursor = JsonDocument.Parse(first.NextCursorJson!))
        {
            Assert.Equal("100", firstCursor.RootElement.GetProperty("historyId").GetString());
            Assert.Equal("300", firstCursor.RootElement.GetProperty("pendingHistoryId").GetString());
            Assert.Equal("m3", firstCursor.RootElement.GetProperty("pendingIds")[0].GetString());
        }

        var second = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX",
                maxMessages: 2, cursorJson: first.NextCursorJson),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(second.Success, second.ErrorCode + ": " + second.SafeError);
        Assert.Single(second.Messages);
        Assert.Equal("gmail:m3", second.Messages[0].CanonicalId);
        using (var secondCursor = JsonDocument.Parse(second.NextCursorJson!))
        {
            Assert.Equal("300", secondCursor.RootElement.GetProperty("historyId").GetString());
            Assert.False(secondCursor.RootElement.TryGetProperty("pendingIds", out _));
        }

        Assert.Equal(1, requests.Count(request =>
            request.Uri.Contains("/users/me/history", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Gmail_initial_list_fetch_resumes_page_token_and_keeps_first_history_id()
    {
        var options = GmailOptions(inbound: true);
        var scopes = EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail);
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path.EndsWith("/users/me/profile", StringComparison.Ordinal))
            {
                Assert.Single(requests);
                return Json(HttpStatusCode.OK, new { emailAddress = "gmail@example.com", historyId = "500" });
            }

            if (path.EndsWith("/users/me/messages", StringComparison.Ordinal))
            {
                if (!query.Contains("pageToken=", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.OK, new
                    {
                        nextPageToken = "list-page-2",
                        messages = new[] { new { id = "m1" }, new { id = "m2" } },
                    });
                }

                Assert.Contains("pageToken=list-page-2", query, StringComparison.Ordinal);
                return Json(HttpStatusCode.OK, new
                {
                    messages = new[] { new { id = "m3" }, new { id = "m4" } },
                });
            }

            var messageResponse = TryGmailMessage(request, "m1")
                ?? TryGmailMessage(request, "m2")
                ?? TryGmailMessage(request, "m3")
                ?? TryGmailMessage(request, "m4");
            if (messageResponse is not null)
            {
                return messageResponse;
            }

            throw new InvalidOperationException("Unexpected Gmail request: " + request.RequestUri);
        }, requests);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var first = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX", maxMessages: 2),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(first.Success, first.ErrorCode + ": " + first.SafeError);
        Assert.Equal(new[] { "gmail:m1", "gmail:m2" }, first.Messages.Select(m => m.CanonicalId).ToArray());
        using (var firstCursor = JsonDocument.Parse(first.NextCursorJson!))
        {
            Assert.False(firstCursor.RootElement.TryGetProperty("historyId", out _));
            Assert.Equal("list-page-2", firstCursor.RootElement.GetProperty("pageToken").GetString());
            Assert.Equal("500", firstCursor.RootElement.GetProperty("pendingHistoryId").GetString());
        }

        var second = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.Gmail, Secret(
                EmailProviderKinds.Gmail, "access", scopes: scopes), "INBOX", maxMessages: 2,
                cursorJson: first.NextCursorJson),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);

        Assert.True(second.Success, second.ErrorCode + ": " + second.SafeError);
        Assert.Equal(new[] { "gmail:m3", "gmail:m4" }, second.Messages.Select(m => m.CanonicalId).ToArray());
        using (var secondCursor = JsonDocument.Parse(second.NextCursorJson!))
        {
            Assert.Equal("500", secondCursor.RootElement.GetProperty("historyId").GetString());
            Assert.False(secondCursor.RootElement.TryGetProperty("pageToken", out _));
        }

        Assert.Equal(2, requests.Count(request =>
            request.Uri.Contains("/users/me/messages?", StringComparison.Ordinal)));
        Assert.Equal(1, requests.Count(request =>
            request.Uri.Contains("/users/me/profile", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Gmail_send_only_verify_requires_usable_mailbox_identity()
    {
        var options = GmailOptions();
        var fresh = Secret(
            EmailProviderKinds.Gmail, "access-sentinel",
            scopes: EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail));
        var handler = new FakeHttpHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/tokeninfo", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new
                {
                    scope = string.Join(' ', EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail)),
                    expires_in = 3600,
                });
            }

            throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
        }, []);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var verified = await provider.VerifyAsync(
            Connection(EmailProviderKinds.Gmail, ""),
            fresh, TimeSpan.FromSeconds(5), new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.False(verified.Success);
        Assert.Equal("provider.identity_unavailable", verified.ErrorCode);
        Assert.DoesNotContain("Gmail account", verified.SafeError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gmail_refresh_rotates_bundle_and_failure_is_safe_auth_failure()
    {
        var options = GmailOptions();
        var expired = Secret(
            EmailProviderKinds.Gmail, "old-access",
            refresh: "old-refresh",
            expires: DateTimeOffset.UtcNow.AddMinutes(-5),
            scopes: [GmailSendScope]);
        var requests = new List<CapturedRequest>();
        string? persisted = null;
        var optionsScopes = EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail);
        var handler = new FakeHttpHandler((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal))
            {
                Assert.Contains("grant_type=refresh_token", body!, StringComparison.Ordinal);
                Assert.Contains("client_secret=client-secret", body!, StringComparison.Ordinal);
                return Json(HttpStatusCode.OK, new
                {
                    access_token = "fresh-access",
                    refresh_token = "new-refresh",
                    expires_in = 3600,
                    scope = string.Join(' ', optionsScopes),
                });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/messages/send", StringComparison.Ordinal))
            {
                Assert.Equal("Bearer fresh-access", request.Headers.Authorization?.ToString());
                return Json(HttpStatusCode.OK, new { id = "gmail-refreshed" });
            }

            throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
        }, requests);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var accepted = await provider.SendAsync(
            SendRequest(EmailProviderKinds.Gmail, expired, "gmail@example.com",
                EmailIds.NewSentMarker(), () => Task.CompletedTask,
                persist: json =>
                {
                    persisted = json;
                    return Task.CompletedTask;
                }),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.Accepted, accepted.Outcome);
        Assert.NotNull(persisted);
        Assert.Contains("new-refresh", persisted!, StringComparison.Ordinal);
        Assert.Contains("fresh-access", persisted!, StringComparison.Ordinal);
        Assert.DoesNotContain("old-access", persisted!, StringComparison.Ordinal);

        var failingHandler = new FakeHttpHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant" });
            }

            throw new InvalidOperationException("Send must not run after refresh failure.");
        }, []);
        var failing = new GmailEmailProvider(
            options, new HttpClient(failingHandler), clientSecret: "client-secret");
        var rejected = await failing.SendAsync(
            SendRequest(EmailProviderKinds.Gmail, expired, "gmail@example.com",
                EmailIds.NewSentMarker(), () => Task.CompletedTask),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.PreHandoffFailed, rejected.Outcome);
        Assert.Equal("connection.auth_failed", rejected.ErrorCode);
        Assert.DoesNotContain("old-refresh", rejected.SafeError ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gmail_quota_429_maps_to_bounded_retry_after_and_verify_revokes_safely()
    {
        var options = GmailOptions();
        var fresh = Secret(
            EmailProviderKinds.Gmail, "access-sentinel",
            scopes: EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail));
        var handler = new FakeHttpHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/messages/send", StringComparison.Ordinal))
            {
                return RetryAfter(HttpStatusCode.TooManyRequests, 45, new
                {
                    error = new
                    {
                        code = 429,
                        errors = new[] { new { reason = "rateLimitExceeded" } },
                    },
                });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/tokeninfo", StringComparison.Ordinal))
            {
                Assert.Contains("access_token=access-sentinel", request.RequestUri.Query, StringComparison.Ordinal);
                return Json(HttpStatusCode.OK, new
                {
                    scope = string.Join(' ', EmailOAuthScopes.Approved(options, EmailProviderKinds.Gmail)),
                    expires_in = 3600,
                });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/users/me/profile", StringComparison.Ordinal))
            {
                // gmail.send cannot read the profile; permission failure must not block verify.
                return Json(HttpStatusCode.Forbidden, new { error = new { code = 403 } });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/revoke", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
        }, []);
        var provider = new GmailEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var throttled = await provider.SendAsync(
            SendRequest(EmailProviderKinds.Gmail, fresh, "mailbox@example.com",
                EmailIds.NewSentMarker(), () => Task.CompletedTask),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.PreHandoffRetryable, throttled.Outcome);
        Assert.Equal("provider.rate_limited", throttled.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(45), throttled.RetryAfter);

        var verified = await provider.VerifyAsync(
            Connection(EmailProviderKinds.Gmail, "mailbox@example.com"),
            fresh, TimeSpan.FromSeconds(5), new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.True(verified.Success, verified.ErrorCode + ": " + verified.SafeError);
        Assert.Equal("mailbox@example.com", verified.AccountLabel);
        Assert.Contains("send", verified.Capabilities);
        Assert.DoesNotContain("fetch", verified.Capabilities);
        Assert.DoesNotContain("access-sentinel", verified.ToString(), StringComparison.Ordinal);

        Assert.True(await provider.RevokeAsync(
            Connection(EmailProviderKinds.Gmail, "mailbox@example.com"),
            fresh, CancellationToken.None));

        var wrongScope = Secret(EmailProviderKinds.Gmail, "access", scopes: [GmailReadScope]);
        var denied = await provider.VerifyAsync(
            Connection(EmailProviderKinds.Gmail, "mailbox@example.com"),
            wrongScope, TimeSpan.FromSeconds(5), new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.False(denied.Success);
        Assert.Equal("email.oauth.scope-not-approved", denied.ErrorCode);
    }

    [Fact]
    public async Task Graph_exchange_rejects_unapproved_scopes_and_application_roles()
    {
        var options = GraphOptions();
        var approved = EmailOAuthScopes.Approved(options, EmailProviderKinds.MicrosoftGraph);
        var extraScopeHandler = new FakeHttpHandler((_, _) =>
            Json(HttpStatusCode.OK, new
            {
                access_token = Jwt(new { upn = "user@example.com" }),
                refresh_token = "refresh",
                expires_in = 3600,
                scope = string.Join(' ', approved.Append("Mail.ReadWrite")),
            }), []);
        var extraProvider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(extraScopeHandler), clientSecret: "client-secret");
        var scopeError = await Assert.ThrowsAsync<EmailOAuthException>(() =>
            extraProvider.ExchangeAuthorizationCodeAsync(
                "code", "verifier", "https://host.example/cb", CancellationToken.None));
        Assert.Equal("email.oauth.scope-not-approved", scopeError.Code);

        var appRoleHandler = new FakeHttpHandler((_, _) =>
            Json(HttpStatusCode.OK, new
            {
                access_token = Jwt(new { upn = "user@example.com", roles = new[] { "Mail.Send" } }),
                refresh_token = "refresh",
                expires_in = 3600,
                scope = string.Join(' ', approved),
            }), []);
        var appRoleProvider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(appRoleHandler), clientSecret: "client-secret");
        var roleError = await Assert.ThrowsAsync<EmailOAuthException>(() =>
            appRoleProvider.ExchangeAuthorizationCodeAsync(
                "code", "verifier", "https://host.example/cb", CancellationToken.None));
        Assert.Equal("email.oauth.application-permissions-rejected", roleError.Code);
    }

    [Fact]
    public async Task Graph_send_is_delegated_and_handles_throttle_and_consent_errors()
    {
        var options = GraphOptions();
        var approved = EmailOAuthScopes.Approved(options, EmailProviderKinds.MicrosoftGraph);
        var token = Jwt(new { upn = "delegated@example.com" });
        var secret = Secret(
            EmailProviderKinds.MicrosoftGraph, token, scopes: approved,
            label: "delegated@example.com");
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/me/sendMail", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.Accepted, new
                {
                    id = "graph-message-1",
                    conversationId = "graph-conversation-1",
                });
            }

            throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
        }, requests);
        var provider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var marker = EmailIds.NewSentMarker();
        var accepted = await provider.SendAsync(
            SendRequest(EmailProviderKinds.MicrosoftGraph, secret, "delegated@example.com",
                marker, () => Task.CompletedTask),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.Accepted, accepted.Outcome);
        Assert.Equal("graph-message-1", accepted.ProviderMessageId);
        Assert.Equal("graph-conversation-1", accepted.ProviderThreadId);
        Assert.NotNull(accepted.RfcMessageId);
        var body = JsonDocument.Parse(requests.Single().Body!).RootElement;
        var message = body.GetProperty("message");
        Assert.Equal("Quarterly update", message.GetProperty("subject").GetString());
        Assert.Equal("Hello from CronusFlow", message.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal("Text", message.GetProperty("body").GetProperty("contentType").GetString());
        Assert.Equal("recipient@example.com",
            message.GetProperty("toRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.True(body.GetProperty("saveToSentItems").GetBoolean());
        var headers = message.GetProperty("internetMessageHeaders").EnumerateArray()
            .ToDictionary(item => item.GetProperty("name").GetString()!,
                item => item.GetProperty("value").GetString()!);
        Assert.Equal(marker, headers["X-StoryForge-Sent-Marker"]);
        Assert.Equal(accepted.RfcMessageId, headers["Message-ID"]);

        var throttledHandler = new FakeHttpHandler((_, _) =>
            RetryAfter(HttpStatusCode.TooManyRequests, 30, new
            {
                error = new { code = "TooManyRequests", message = "throttled" },
            }), []);
        var throttledProvider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(throttledHandler), clientSecret: "client-secret");
        var throttled = await throttledProvider.SendAsync(
            SendRequest(EmailProviderKinds.MicrosoftGraph, secret, "delegated@example.com",
                EmailIds.NewSentMarker(), () => Task.CompletedTask),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.PreHandoffRetryable, throttled.Outcome);
        Assert.Equal("provider.rate_limited", throttled.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(30), throttled.RetryAfter);

        var consentHandler = new FakeHttpHandler((_, _) =>
            Json(HttpStatusCode.Forbidden, new
            {
                error = new { code = "Authorization_RequestDenied", message = "consent required" },
            }), []);
        var consentProvider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(consentHandler), clientSecret: "client-secret");
        var consent = await consentProvider.SendAsync(
            SendRequest(EmailProviderKinds.MicrosoftGraph, secret, "delegated@example.com",
                EmailIds.NewSentMarker(), () => Task.CompletedTask),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.PreHandoffFailed, consent.Outcome);
        Assert.Equal("provider.consent_required", consent.ErrorCode);
        Assert.DoesNotContain(token, consent.SafeError ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Graph_fetch_requires_read_scope_rejects_attachments_and_never_downloads_them()
    {
        var disabledOptions = GraphOptions();
        var disabledProvider = new MicrosoftGraphEmailProvider(
            disabledOptions,
            new HttpClient(new FakeHttpHandler((_, _) => throw new InvalidOperationException(), [])),
            clientSecret: "client-secret");
        var denied = await disabledProvider.FetchAsync(
            FetchRequest(EmailProviderKinds.MicrosoftGraph, Secret(
                EmailProviderKinds.MicrosoftGraph, Jwt(new { upn = "u@example.com" }),
                scopes: EmailOAuthScopes.Approved(disabledOptions, EmailProviderKinds.MicrosoftGraph)),
                "INBOX"),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.False(denied.Success);
        Assert.Equal("email.oauth.scope-not-approved", denied.ErrorCode);

        var options = GraphOptions(inbound: true);
        var scopes = EmailOAuthScopes.Approved(options, EmailProviderKinds.MicrosoftGraph);
        Assert.Contains(EmailOAuthScopes.MicrosoftMailRead, scopes);
        var secret = Secret(
            EmailProviderKinds.MicrosoftGraph, Jwt(new { upn = "u@example.com" }),
            scopes: scopes, label: "u@example.com");
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/mailFolders/inbox/messages/delta", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new Dictionary<string, object?>
                {
                    ["value"] = new object[]
                    {
                        new { id = "m1", hasAttachments = false, size = 500 },
                        new { id = "m2", hasAttachments = true, size = 500 },
                        new { id = "m3", hasAttachments = false, size = 2 * 1024 * 1024 },
                    },
                    ["@odata.deltaLink"] =
                        "https://graph.microsoft.com/v1.0/me/mailFolders/inbox/messages/delta?$deltatoken=next",
                });
            }

            if (path.EndsWith("/me/messages/m1", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, new Dictionary<string, object?>
                {
                    ["id"] = "m1",
                    ["conversationId"] = "conv1",
                    ["subject"] = "Graph inbound",
                    ["from"] = new Dictionary<string, object?>
                    {
                        ["emailAddress"] = new Dictionary<string, object?>
                        {
                            ["address"] = "alice@example.com",
                        },
                    },
                    ["body"] = new Dictionary<string, object?>
                    {
                        ["contentType"] = "html",
                        ["content"] = "<p>Hello <b>Graph</b><script>bad()</script></p>",
                    },
                    ["internetMessageHeaders"] = new object[]
                    {
                        new { name = "Received", value = "from mail.example by mx.example with esmtps id 1" },
                        new { name = "Message-ID", value = "<graph-m1@example.com>" },
                        new { name = "Authentication-Results", value = "mx.example; spf=pass; dkim=pass; header.d=example.com; header.from=example.com; dmarc=pass" },
                    },
                    ["hasAttachments"] = false,
                    ["size"] = 500,
                });
            }

            if (path.Contains("/me/messages/m2", StringComparison.Ordinal)
                || path.Contains("/me/messages/m3", StringComparison.Ordinal)
                || path.Contains("/attachments", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Attachments/oversize messages must not be fetched.");
            }

            throw new InvalidOperationException("Unexpected Graph request: " + request.RequestUri);
        }, requests);
        var provider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var fetch = await provider.FetchAsync(
            FetchRequest(EmailProviderKinds.MicrosoftGraph, secret, "INBOX"),
            new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.True(fetch.Success, fetch.ErrorCode + ": " + fetch.SafeError);
        Assert.Single(fetch.Messages);
        var message = fetch.Messages[0];
        Assert.Equal("graph:m1", message.CanonicalId);
        Assert.Equal("m1", message.ProviderMessageId);
        Assert.Equal("conv1", message.ProviderThreadId);
        Assert.Equal("Graph inbound", message.Subject);
        Assert.Contains("Hello Graph", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("bad()", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", message.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("alice@example.com", message.SenderAddress);
        Assert.Equal("pass", message.SenderAuthResult);
        Assert.Contains(fetch.Rejected, item => item.CanonicalId == "graph:m2"
            && item.ReasonCode == "email.fetch.attachments_not_allowed");
        Assert.Contains(fetch.Rejected, item => item.CanonicalId == "graph:m3"
            && item.ReasonCode == "email.fetch.oversize");
        Assert.Contains("deltatoken=next", fetch.NextCursorJson!, StringComparison.Ordinal);
        Assert.DoesNotContain(requests, request =>
            request.Uri.Contains("/me/messages/m2", StringComparison.Ordinal)
            || request.Uri.Contains("/me/messages/m3", StringComparison.Ordinal)
            || request.Uri.Contains("/attachments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Graph_verify_refreshes_delegated_token_and_revocation_uses_session_endpoint()
    {
        var options = GraphOptions();
        var approved = EmailOAuthScopes.Approved(options, EmailProviderKinds.MicrosoftGraph);
        var expired = Secret(
            EmailProviderKinds.MicrosoftGraph,
            Jwt(new { upn = "old@example.com" }),
            refresh: "old-refresh",
            expires: DateTimeOffset.UtcNow.AddMinutes(-5),
            scopes: approved,
            label: "delegated@example.com");
        var requests = new List<CapturedRequest>();
        var handler = new FakeHttpHandler((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                Assert.Contains("grant_type=refresh_token", body!, StringComparison.Ordinal);
                return Json(HttpStatusCode.OK, new
                {
                    access_token = Jwt(new { upn = "delegated@example.com" }),
                    refresh_token = "rotated-refresh",
                    expires_in = 3600,
                    scope = string.Join(' ', approved),
                });
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri.AbsolutePath.EndsWith("/me/revokeSignInSessions", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException("Unexpected Graph request: " + request.RequestUri);
        }, requests);
        var provider = new MicrosoftGraphEmailProvider(
            options, new HttpClient(handler), clientSecret: "client-secret");
        var verified = await provider.VerifyAsync(
            Connection(EmailProviderKinds.MicrosoftGraph, "delegated@example.com"),
            expired, TimeSpan.FromSeconds(5), new LocalEmailHostAllowlist([]),
            CancellationToken.None);
        Assert.True(verified.Success, verified.ErrorCode + ": " + verified.SafeError);
        Assert.Equal("delegated@example.com", verified.AccountLabel);
        Assert.Contains("send", verified.Capabilities);
        Assert.DoesNotContain("fetch", verified.Capabilities);
        Assert.NotNull(verified.UpdatedSecretJson);
        Assert.Contains("rotated-refresh", verified.UpdatedSecretJson!, StringComparison.Ordinal);
        Assert.True(await provider.RevokeAsync(
            Connection(EmailProviderKinds.MicrosoftGraph, "delegated@example.com"),
            verified.UpdatedSecretJson!, CancellationToken.None));
    }

    private static HttpResponseMessage? TryGmailMessage(HttpRequestMessage request, string id)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = request.RequestUri.Query;
        if (!path.EndsWith($"/users/me/messages/{id}", StringComparison.Ordinal))
        {
            return null;
        }

        if (query.Contains("format=metadata", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, new
            {
                id,
                sizeEstimate = 120,
                payload = new { mimeType = "text/plain" },
            });
        }

        if (query.Contains("format=full", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, new
            {
                id,
                threadId = "t-" + id,
                payload = new
                {
                    mimeType = "text/plain",
                    headers = new object[]
                    {
                        new { name = "From", value = "Alice <alice@example.com>" },
                        new { name = "Subject", value = "Inbound " + id },
                        new { name = "Message-ID", value = $"<{id}@example.com>" },
                    },
                    body = new { data = Base64Url("Body " + id) },
                },
            });
        }

        return null;
    }

    private static EmailOptions GmailOptions(bool inbound = false) => new()
    {
        TrustedRelayAuthServIds = ["mx.example"],
        Google = new EmailGoogleOptions
        {
            Enabled = true,
            ClientId = "google-client",
            RedirectUri = "https://host.example/email/callback",
            InboundReadEnabled = inbound,
            RestrictedScopeReviewAccepted = inbound,
        },
    };

    private static EmailOptions GraphOptions(bool inbound = false) => new()
    {
        TrustedRelayAuthServIds = ["mx.example"],
        Microsoft = new EmailMicrosoftOptions
        {
            Enabled = true,
            ClientId = "ms-client",
            TenantId = "tenant",
            RedirectUri = "https://host.example/email/callback",
            InboundReadEnabled = inbound,
        },
    };

    private static EmailConnectionRecord Connection(string provider, string label) =>
        new(
            Org,
            ConnectionId,
            "OAuth mailbox",
            provider,
            EmailConnectionStatuses.Active,
            provider == EmailProviderKinds.MicrosoftGraph ? """{"tenantId":"tenant"}""" : "{}",
            EmailSecretReferences.ForConnection(Org, ConnectionId),
            "[]",
            "[]",
            label,
            1,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null);

    private static string Secret(
        string provider,
        string accessToken,
        string? refresh = null,
        DateTimeOffset? expires = null,
        IReadOnlyList<string>? scopes = null,
        string? label = null) =>
        new EmailOAuthSecret(
            provider,
            accessToken,
            refresh,
            expires ?? DateTimeOffset.UtcNow.AddHours(1),
            scopes ?? [],
            label).ToJson();

    private static EmailProviderSendRequest SendRequest(
        string provider,
        string secret,
        string accountLabel,
        string sentMarker,
        Func<Task> beforeHandoff,
        Func<string, Task>? persist = null)
    {
        var version = new EmailDraftVersionRecord(
            Org,
            "emd_oauth",
            1,
            ConnectionId,
            accountLabel,
            null,
            null,
            null,
            null,
            "Quarterly update",
            "Hello from CronusFlow",
            "[\"recipient@example.com\"]",
            "[]",
            "[]",
            "[]",
            new string('a', 64),
            "alice",
            null,
            DateTimeOffset.UtcNow);
        return new EmailProviderSendRequest(
            Connection(provider, accountLabel),
            secret,
            version,
            [],
            [],
            sentMarker,
            TimeSpan.FromSeconds(5),
            _ =>
            {
                beforeHandoff();
                return Task.CompletedTask;
            },
            PersistSecretAsync: persist);
    }

    private static EmailProviderFetchRequest FetchRequest(
        string provider,
        string secret,
        string folder,
        int maxMessages = 10,
        string? cursorJson = null) =>
        new(
            Connection(provider, "mailbox@example.com"),
            secret,
            folder,
            0,
            0,
            EmailInboundLimits.MinMessageBytes,
            maxMessages,
            TimeSpan.FromSeconds(5),
            [],
            [],
            CursorJson: cursorJson);

    private static string Jwt(object payload)
    {
        var header = Base64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var body = Base64Url(JsonSerializer.Serialize(payload));
        return $"{header}.{body}.signature";
    }

    private static string Base64Url(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] DecodeBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
        return Convert.FromBase64String(normalized);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage RetryAfter(HttpStatusCode status, int seconds, object body)
    {
        var response = Json(status, body);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
            TimeSpan.FromSeconds(seconds));
        return response;
    }

    private sealed record CapturedRequest(
        string Method,
        string Uri,
        string? Authorization,
        string? Body);

    private sealed class FakeHttpHandler(
        Func<HttpRequestMessage, string?, HttpResponseMessage> responder,
        List<CapturedRequest> requests) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            requests.Add(new CapturedRequest(
                request.Method.Method,
                request.RequestUri?.ToString() ?? string.Empty,
                request.Headers.Authorization?.ToString(),
                body));
            return responder(request, body);
        }
    }
}
