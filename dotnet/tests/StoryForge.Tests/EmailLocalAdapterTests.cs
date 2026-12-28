using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using StoryForge.App.Web.Email;
using StoryForge.Email;

namespace StoryForge.Tests;

public sealed class EmailLocalAdapterTests
{
    private const string Org = "org_local_adapter";
    private const string ConnectionId = "emc_local_adapter";

    private static Func<int, int> MapPorts(FakeSmtpServer? smtp = null, FakeImapServer? imap = null) =>
        port => port switch
        {
            465 or 587 when smtp is not null => smtp.Port,
            993 or 143 when imap is not null => imap.Port,
            _ => port,
        };

    [Fact]
    public async Task Local_adapter_verifies_without_send_and_rejects_disallowed_host()
    {
        using var host = new LocalHost();
        using var smtp = new FakeSmtpServer();
        using var imap = new FakeImapServer(new Dictionary<int, string>());
        var provider = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp, imap));
        var result = await provider.VerifyAsync(
            host.Connection,
            host.Secret,
            TimeSpan.FromSeconds(5),
            host.Allowlist,
            CancellationToken.None);
        Assert.True(result.Success, result.ErrorCode + ": " + result.SafeError);
        Assert.Equal("sender@example.com", result.AccountLabel);
        Assert.Equal(0, smtp.DataCount);
        Assert.Contains("send", result.Capabilities);

        var disallowed = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp, imap));
        var denied = await disallowed.VerifyAsync(
            host.Connection,
            host.Secret,
            TimeSpan.FromSeconds(2),
            new LocalEmailHostAllowlist(["127.0.0.1:587", "127.0.0.1:143"]),
            CancellationToken.None);
        Assert.False(denied.Success);
        Assert.Equal("email.validation", denied.ErrorCode);
    }

    [Fact]
    public async Task Local_smtp_send_classifies_auth_certificate_and_success()
    {
        using var host = new LocalHost();
        using (var smtp = new FakeSmtpServer(rejectAuth: true))
        {
            var provider = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp));
            var result = await provider.SendAsync(
                host.SendRequest(EmailIds.NewSentMarker(), () => Task.CompletedTask),
                host.Allowlist,
                CancellationToken.None);
            Assert.Equal(EmailProviderSendOutcome.PreHandoffFailed, result.Outcome);
            Assert.Equal("connection.auth_failed", result.ErrorCode);
            Assert.Equal(0, smtp.DataCount);
        }

        using (var smtp = new FakeSmtpServer())
        {
            // The default adapter validates certificates and rejects a self-signed test cert.
            var strict = new LocalSmtpImapEmailProvider(connectPortSelector: MapPorts(smtp));
            var certFailure = await strict.SendAsync(
                host.SendRequest(EmailIds.NewSentMarker(), () => Task.CompletedTask),
                host.Allowlist,
                CancellationToken.None);
            Assert.Equal(EmailProviderSendOutcome.PreHandoffFailed, certFailure.Outcome);
            Assert.Equal("connection.tls_failed", certFailure.ErrorCode);
        }

        using (var smtp = new FakeSmtpServer())
        {
            var beforeHandoff = 0;
            var provider = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp));
            var result = await provider.SendAsync(
                host.SendRequest(EmailIds.NewSentMarker(), () =>
                {
                    beforeHandoff++;
                    return Task.CompletedTask;
                }),
                host.Allowlist,
                CancellationToken.None);
            Assert.Equal(EmailProviderSendOutcome.Accepted, result.Outcome);
            Assert.Equal(1, beforeHandoff);
            Assert.Equal(1, smtp.DataCount);
            Assert.NotNull(result.RfcMessageId);
            Assert.Contains("smtp:", result.ProviderMessageId, StringComparison.Ordinal);
            Assert.Contains("X-StoryForge-Sent-Marker", smtp.LastData, StringComparison.Ordinal);
            Assert.Contains("Content-Type: text/plain", smtp.LastData, StringComparison.Ordinal);
            Assert.DoesNotContain("smtp-secret-sentinel", smtp.LastData, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("from:alice@example.com\r\nTo: sender@example.com\r\nSubject: Forged\r\nMessage-ID: <forged-1@example.com>\r\nAuthentication-Results: mx.example; spf=pass; dkim=pass; header.from=example.com; dmarc=pass\r\nContent-Type: text/plain\r\n\r\nBody", "unavailable")]
    [InlineData("Received: from evil.example by evil.example with esmtps id 1\r\nFrom: alice@example.com\r\nTo: sender@example.com\r\nSubject: Forged\r\nMessage-ID: <forged-2@example.com>\r\nAuthentication-Results: mx.example; spf=pass; dkim=pass; header.from=example.com; dmarc=pass\r\nContent-Type: text/plain\r\n\r\nBody", "unavailable")]
    [InlineData("Received: from mail.example by mx.example with esmtps id 1\r\nFrom: alice@example.com\r\nTo: sender@example.com\r\nSubject: Forged\r\nMessage-ID: <forged-3@example.com>\r\nAuthentication-Results: other.example; spf=pass; dkim=pass; header.from=example.com; dmarc=pass\r\nContent-Type: text/plain\r\n\r\nBody", "unavailable")]
    [InlineData("Received: from mail.example by mx.example with esmtps id 1\r\nFrom: alice@example.com\r\nTo: sender@example.com\r\nSubject: Forged\r\nMessage-ID: <forged-4@example.com>\r\nAuthentication-Results: mx.example; spf=pass; dkim=pass; header.d=example.com; header.from=other.example; dmarc=pass\r\nContent-Type: text/plain\r\n\r\nBody", "unavailable")]
    [InlineData("Received: from mail.example by mx.example with esmtps id 1\r\nFrom: alice@example.com\r\nTo: sender@example.com\r\nSubject: Forged\r\nMessage-ID: <forged-5@example.com>\r\nAuthentication-Results: mx.example; spf=fail; dkim=fail; header.from=example.com; dmarc=fail\r\nAuthentication-Results: mx.example; spf=pass; dkim=pass; header.d=example.com; header.from=example.com; dmarc=pass\r\nContent-Type: text/plain\r\n\r\nBody", "fail")]
    [InlineData("Received: from mail.example by mx.example with esmtps id 1\r\nFrom: alice@example.com\r\nTo: sender@example.com\r\nSubject: Forged\r\nMessage-ID: <forged-6@example.com>\r\nAuthentication-Results: mx.example; spf=pass; dkim=pass; header.d=evil.example; header.from=example.com; dmarc=fail\r\nContent-Type: text/plain\r\n\r\nBody", "fail")]
    public void Mime_authentication_requires_trusted_transport_origin_first_evidence_and_from_alignment(
        string raw, string expected)
    {
        var parsed = EmailMime.TryParseBoundedMessage(
            raw, 65536, out var message, out var errorCode, ["mx.example"]);
        Assert.True(parsed, errorCode);
        Assert.NotNull(message);
        Assert.Equal(expected, message!.SenderAuthResult);
    }

    [Fact]
    public async Task Local_imap_fetch_is_bounded_resumes_cursor_and_suppresses_sent_marker()
    {
        using var host = new LocalHost();
        var raw = "Received: from mail.example by mx.example with esmtps id 1\r\n" +
            "From: alice@example.com\r\nTo: sender@example.com\r\n" +
            "Subject: Inbound hello\r\nMessage-ID: <inbound-1@example.com>\r\n" +
            "Authentication-Results: mx.example; spf=pass; dkim=pass; header.d=example.com; header.from=example.com; dmarc=pass\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: 7bit\r\n\r\n" +
            "Hello inbound body";
        var sentRaw = "From: sender@example.com\r\nTo: sender@example.com\r\n" +
            "Subject: Sent copy\r\nMessage-ID: <sent-1@example.com>\r\n" +
            "X-StoryForge-Sent-Marker: sf-example\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: 7bit\r\n\r\n" +
            "Sent body";
        var messages = new Dictionary<int, string> { [1] = raw, [4] = sentRaw };
        using var imap = new FakeImapServer(messages);
        var provider = new LocalSmtpImapEmailProvider(
            host.TrustCertificate,
            MapPorts(imap: imap),
            trustedAuthServIds: ["mx.example"]);
        var first = await provider.FetchAsync(
            host.FetchRequest(uidValidity: 0, lastUid: 0),
            host.Allowlist,
            CancellationToken.None);
        Assert.True(first.Success, first.ErrorCode + ": " + first.SafeError);
        Assert.Equal(42, first.UidValidity);
        Assert.Single(first.Messages);
        Assert.Equal("imap:INBOX:42:1", first.Messages[0].CanonicalId);
        Assert.Equal("Inbound hello", first.Messages[0].Subject);
        Assert.Equal("Hello inbound body", first.Messages[0].TextBody);
        Assert.Equal("pass", first.Messages[0].SenderAuthResult);
        Assert.Equal("alice@example.com", first.Messages[0].SenderAddress);
        Assert.Contains(first.Rejected, item => item.Uid == 2
            && item.ReasonCode == "email.fetch.oversize");
        Assert.Contains(first.Rejected, item => item.Uid == 3
            && item.ReasonCode == "email.fetch.attachments_not_allowed");
        Assert.Equal([1, 4], imap.BodyFetchUids);
        Assert.DoesNotContain(2, imap.BodyFetchUids);
        Assert.DoesNotContain(3, imap.BodyFetchUids);

        var second = await provider.FetchAsync(
            host.FetchRequest(uidValidity: 42, lastUid: 1),
            host.Allowlist,
            CancellationToken.None);
        Assert.True(second.Success);
        Assert.Empty(second.Messages);
        Assert.Equal(2, imap.MetadataCommands.Count);
        Assert.Contains("UID FETCH 2:*", imap.MetadataCommands[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_adapter_timeout_is_safe_and_contains_no_secret()
    {
        using var host = new LocalHost();
        using var smtp = new FakeSmtpServer(hang: true);
        var provider = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp));
        var result = await provider.VerifyAsync(
            host.Connection,
            host.Secret,
            TimeSpan.FromMilliseconds(150),
            host.Allowlist,
            CancellationToken.None);
        Assert.False(result.Success);
        Assert.Equal("provider.timeout", result.ErrorCode);
        Assert.DoesNotContain("smtp-secret-sentinel", result.SafeError ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("imap-secret-sentinel", result.SafeError ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_smtp_starttls_on_port_587_upgrades_tls_before_auth_and_data()
    {
        using var host = new LocalHost(startTls: true);
        using var smtp = new FakeSmtpServer(startTls: true);
        var provider = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp));
        var result = await provider.SendAsync(
            host.SendRequest(EmailIds.NewSentMarker(), () => Task.CompletedTask),
            host.Allowlist,
            CancellationToken.None);
        Assert.Equal(EmailProviderSendOutcome.Accepted, result.Outcome);
        Assert.Equal(1, smtp.StartTlsCount);
        Assert.True(smtp.TlsUpgraded);
        Assert.True(smtp.SecureCommandCount > 0);
        Assert.Equal(1, smtp.DataCount);
    }

    [Fact]
    public async Task Local_adapter_verifies_and_fetches_over_starttls_on_ports_587_and_143()
    {
        using var host = new LocalHost(startTls: true);
        using var smtp = new FakeSmtpServer(startTls: true);
        var raw = "From: alice@example.com\r\nTo: sender@example.com\r\n" +
            "Subject: Inbound over STARTTLS\r\nMessage-ID: <starttls-1@example.com>\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: 7bit\r\n\r\n" +
            "Hello STARTTLS body";
        using var imap = new FakeImapServer(new Dictionary<int, string> { [1] = raw }, startTls: true);
        var provider = new LocalSmtpImapEmailProvider(host.TrustCertificate, MapPorts(smtp, imap));

        var verify = await provider.VerifyAsync(
            host.Connection,
            host.Secret,
            TimeSpan.FromSeconds(5),
            host.Allowlist,
            CancellationToken.None);
        Assert.True(verify.Success, verify.ErrorCode + ": " + verify.SafeError);
        Assert.Equal(1, smtp.StartTlsCount);
        Assert.True(smtp.TlsUpgraded);
        Assert.True(smtp.SecureCommandCount > 0);
        Assert.Equal(1, imap.StartTlsCount);
        Assert.True(imap.TlsUpgraded);
        Assert.True(imap.SecureCommandCount > 0);

        var fetch = await provider.FetchAsync(
            host.FetchRequest(uidValidity: 0, lastUid: 0),
            host.Allowlist,
            CancellationToken.None);
        Assert.True(fetch.Success, fetch.ErrorCode + ": " + fetch.SafeError);
        Assert.Single(fetch.Messages);
        Assert.Equal("Inbound over STARTTLS", fetch.Messages[0].Subject);
        Assert.Equal("Hello STARTTLS body", fetch.Messages[0].TextBody);
        Assert.Equal(2, imap.StartTlsCount);
        Assert.True(imap.TlsUpgraded);
        Assert.Equal(1, smtp.StartTlsCount);
    }

    [Fact]
    public async Task Local_adapter_starttls_certificate_failure_is_classified()
    {
        using var host = new LocalHost(startTls: true);
        using (var smtp = new FakeSmtpServer(startTls: true))
        {
            var strict = new LocalSmtpImapEmailProvider(connectPortSelector: MapPorts(smtp));
            var result = await strict.SendAsync(
                host.SendRequest(EmailIds.NewSentMarker(), () => Task.CompletedTask),
                host.Allowlist,
                CancellationToken.None);
            Assert.Equal(EmailProviderSendOutcome.PreHandoffFailed, result.Outcome);
            Assert.Equal("connection.tls_failed", result.ErrorCode);
            Assert.Equal(1, smtp.StartTlsCount);
            Assert.Equal(0, smtp.DataCount);
        }

        using (var imap = new FakeImapServer(new Dictionary<int, string>(), startTls: true))
        {
            var strict = new LocalSmtpImapEmailProvider(connectPortSelector: MapPorts(imap: imap));
            var result = await strict.FetchAsync(
                host.FetchRequest(uidValidity: 0, lastUid: 0),
                host.Allowlist,
                CancellationToken.None);
            Assert.False(result.Success);
            Assert.Equal("connection.tls_failed", result.ErrorCode);
            Assert.Equal(1, imap.StartTlsCount);
        }
    }

    private sealed class LocalHost : IDisposable
    {
        private readonly RSA _rsa;
        private readonly X509Certificate2 _certificate;

        public LocalHost(bool startTls = false)
        {
            _rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=localhost", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            _certificate = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var tlsMode = startTls ? "starttls" : "implicit";
            var smtpPort = startTls ? 587 : 465;
            var imapPort = startTls ? 143 : 993;
            Allowlist = startTls
                ? new LocalEmailHostAllowlist(["127.0.0.1:587", "127.0.0.1:143"])
                : new LocalEmailHostAllowlist(["127.0.0.1:465", "127.0.0.1:993"]);
            Secret = """{"username":"sender@example.com","smtpPassword":"smtp-secret-sentinel","imapPassword":"imap-secret-sentinel"}""";
            Connection = new EmailConnectionRecord(
                Org,
                ConnectionId,
                "Local mailbox",
                EmailProviderKinds.LocalSmtpImap,
                EmailConnectionStatuses.Active,
                $$"""{"fromAddress":"sender@example.com","fromName":"Sender","imapHost":"127.0.0.1","imapPort":{{imapPort}},"smtpHost":"127.0.0.1","smtpPort":{{smtpPort}},"tlsMode":"{{tlsMode}}","folder":"INBOX"}""",
                EmailSecretReferences.ForConnection(Org, ConnectionId),
                "[]",
                "[]",
                "sender@example.com",
                1,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                null,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                null);
        }

        public LocalEmailHostAllowlist Allowlist { get; }
        public string Secret { get; }
        public EmailConnectionRecord Connection { get; }

        public bool TrustCertificate(X509Certificate2? certificate, SslPolicyErrors errors) =>
            certificate is not null;

        public EmailProviderSendRequest SendRequest(
            string sentMarker,
            Func<Task> beforeHandoff)
        {
            var version = new EmailDraftVersionRecord(
                Org,
                "emd_local",
                1,
                ConnectionId,
                "sender@example.com",
                null,
                null,
                null,
                null,
                "Subject",
                "Body",
                "[\"recipient@example.com\"]",
                "[]",
                "[]",
                "[]",
                new string('a', 64),
                "alice",
                null,
                DateTimeOffset.UtcNow);
            return new EmailProviderSendRequest(
                Connection,
                Secret,
                version,
                [],
                [],
                sentMarker,
                TimeSpan.FromSeconds(5),
                _ =>
                {
                    beforeHandoff();
                    return Task.CompletedTask;
                });
        }

        public EmailProviderFetchRequest FetchRequest(int uidValidity, int lastUid) =>
            new(
                Connection,
                Secret,
                "INBOX",
                uidValidity,
                lastUid,
                256 * 1024,
                10,
                TimeSpan.FromSeconds(5),
                [],
                []);

        public void Dispose()
        {
            _certificate.Dispose();
            _rsa.Dispose();
        }
    }

    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly RSA _rsa;
        private readonly X509Certificate2 _certificate;
        private readonly bool _rejectAuth;
        private readonly bool _hang;
        private readonly bool _startTls;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _acceptLoop;

        public FakeSmtpServer(bool rejectAuth = false, bool hang = false, bool startTls = false)
        {
            _rejectAuth = rejectAuth;
            _hang = hang;
            _startTls = startTls;
            _certificate = SelfSigned(out _rsa);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public int DataCount { get; private set; }
        public string LastData { get; private set; } = string.Empty;
        public int StartTlsCount { get; private set; }
        public bool TlsUpgraded { get; private set; }
        public int SecureCommandCount { get; private set; }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                StreamReader? reader = null;
                StreamWriter? writer = null;
                try
                {
                    var upgraded = false;
                    Stream stream = client.GetStream();
                    if (!_startTls)
                    {
                        stream = await AcceptTlsAsync(stream).ConfigureAwait(false);
                        upgraded = true;
                    }

                    if (_hang)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), _stop.Token).ConfigureAwait(false);
                        return;
                    }

                    reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                    writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
                    {
                        NewLine = "\r\n",
                        AutoFlush = true,
                    };
                    await writer.WriteLineAsync("220 localhost ESMTP").ConfigureAwait(false);
                    string? authStage = null;
                    var inData = false;
                    var data = new StringBuilder();
                    while (true)
                    {
                        var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                        if (line is null)
                        {
                            return;
                        }

                        if (upgraded)
                        {
                            SecureCommandCount++;
                        }

                        if (inData)
                        {
                            if (line == ".")
                            {
                                inData = false;
                                DataCount++;
                                LastData = data.ToString();
                                await writer.WriteLineAsync("250 2.0.0 queued as fake-smtp-id")
                                    .ConfigureAwait(false);
                            }
                            else
                            {
                                data.AppendLine(line);
                            }

                            continue;
                        }

                        if (authStage == "user")
                        {
                            authStage = "pass";
                            await writer.WriteLineAsync("334 UGFzc3dvcmQ6").ConfigureAwait(false);
                            continue;
                        }

                        if (authStage == "pass")
                        {
                            authStage = null;
                            await writer.WriteLineAsync(
                                _rejectAuth ? "535 5.7.8 Authentication failed" : "235 2.7.0 Authentication successful")
                                .ConfigureAwait(false);
                            continue;
                        }

                        var upper = line.ToUpperInvariant();
                        if (upper.StartsWith("EHLO", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync(
                                !upgraded
                                    ? "250-localhost\r\n250-STARTTLS\r\n250 SIZE 20971520"
                                    : "250-localhost\r\n250 SIZE 20971520")
                                .ConfigureAwait(false);
                        }
                        else if (upper == "STARTTLS" && _startTls && !upgraded)
                        {
                            StartTlsCount++;
                            await writer.WriteLineAsync("220 2.0.0 Ready to start TLS")
                                .ConfigureAwait(false);
                            await writer.FlushAsync(_stop.Token).ConfigureAwait(false);
                            reader.Dispose();
                            writer.Dispose();
                            stream = await AcceptTlsAsync(stream).ConfigureAwait(false);
                            upgraded = true;
                            reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                            writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
                            {
                                NewLine = "\r\n",
                                AutoFlush = true,
                            };
                        }
                        else if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
                        {
                            if (!upgraded)
                            {
                                await writer.WriteLineAsync("530 5.7.0 Must issue a STARTTLS command first")
                                    .ConfigureAwait(false);
                                continue;
                            }

                            authStage = "user";
                            await writer.WriteLineAsync("334 VXNlcm5hbWU6").ConfigureAwait(false);
                        }
                        else if (upper.StartsWith("MAIL FROM", StringComparison.Ordinal)
                                 || upper.StartsWith("RCPT TO", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync("250 2.1.0 OK").ConfigureAwait(false);
                        }
                        else if (upper == "DATA")
                        {
                            inData = true;
                            data.Clear();
                            await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>")
                                .ConfigureAwait(false);
                        }
                        else if (upper == "QUIT")
                        {
                            await writer.WriteLineAsync("221 2.0.0 Bye").ConfigureAwait(false);
                            return;
                        }
                        else
                        {
                            await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception)
                {
                    // Expected for certificate rejection and timeout tests.
                }
                finally
                {
                    reader?.Dispose();
                    writer?.Dispose();
                }
            }
        }

        private async Task<Stream> AcceptTlsAsync(Stream stream)
        {
            var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, _stop.Token).ConfigureAwait(false);
            TlsUpgraded = true;
            return ssl;
        }

        private static X509Certificate2 SelfSigned(out RSA rsa)
        {
            rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var ephemeral = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return new X509Certificate2(
                ephemeral.Export(X509ContentType.Pfx, "storyforge-test"),
                "storyforge-test",
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                _acceptLoop.Wait(TimeSpan.FromSeconds(1));
            }
            catch (Exception)
            {
                // Ignore server shutdown timing.
            }

            _certificate.Dispose();
            _rsa.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class FakeImapServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly RSA _rsa;
        private readonly X509Certificate2 _certificate;
        private readonly IReadOnlyDictionary<int, string> _messages;
        private readonly bool _startTls;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _acceptLoop;

        public FakeImapServer(IReadOnlyDictionary<int, string> messages, bool startTls = false)
        {
            _messages = messages;
            _startTls = startTls;
            _certificate = SelfSigned(out _rsa);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public List<int> BodyFetchUids { get; } = [];
        public List<string> MetadataCommands { get; } = [];
        public int StartTlsCount { get; private set; }
        public bool TlsUpgraded { get; private set; }
        public int SecureCommandCount { get; private set; }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                StreamReader? reader = null;
                StreamWriter? writer = null;
                try
                {
                    var upgraded = false;
                    Stream stream = client.GetStream();
                    if (!_startTls)
                    {
                        stream = await AcceptTlsAsync(stream).ConfigureAwait(false);
                        upgraded = true;
                    }

                    reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                    writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
                    {
                        NewLine = "\r\n",
                        AutoFlush = true,
                    };
                    await writer.WriteLineAsync("* OK localhost IMAP4rev1 ready").ConfigureAwait(false);
                    while (true)
                    {
                        var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                        if (line is null)
                        {
                            return;
                        }

                        var space = line.IndexOf(' ');
                        var tag = space < 0 ? line : line[..space];
                        var command = space < 0 ? string.Empty : line[(space + 1)..];
                        var upper = command.ToUpperInvariant();
                        if (upper == "STARTTLS" && _startTls && !upgraded)
                        {
                            StartTlsCount++;
                            await writer.WriteLineAsync($"{tag} OK Begin TLS negotiation now")
                                .ConfigureAwait(false);
                            await writer.FlushAsync(_stop.Token).ConfigureAwait(false);
                            reader.Dispose();
                            writer.Dispose();
                            stream = await AcceptTlsAsync(stream).ConfigureAwait(false);
                            upgraded = true;
                            reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
                            writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
                            {
                                NewLine = "\r\n",
                                AutoFlush = true,
                            };
                            continue;
                        }

                        if (!upgraded)
                        {
                            await writer.WriteLineAsync($"{tag} NO Must issue a STARTTLS command first")
                                .ConfigureAwait(false);
                            continue;
                        }

                        if (upgraded)
                        {
                            SecureCommandCount++;
                        }

                        if (upper.StartsWith("LOGIN", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync($"{tag} OK LOGIN completed").ConfigureAwait(false);
                        }
                        else if (upper.StartsWith("SELECT", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync(
                                $"* 4 EXISTS\r\n* OK [UIDVALIDITY 42] UIDs valid\r\n{tag} OK [READ-WRITE] SELECT completed")
                                .ConfigureAwait(false);
                        }
                        else if (upper.StartsWith("UID FETCH", StringComparison.Ordinal)
                                 && upper.Contains("BODYSTRUCTURE", StringComparison.Ordinal))
                        {
                            lock (MetadataCommands)
                            {
                                MetadataCommands.Add(command);
                            }

                            var range = command.Split(' ')[2];
                            if (range.StartsWith("2:", StringComparison.Ordinal))
                            {
                                await writer.WriteLineAsync($"{tag} OK FETCH completed").ConfigureAwait(false);
                                continue;
                            }

                            var raw1 = _messages.TryGetValue(1, out var one) ? one : string.Empty;
                            var raw4 = _messages.TryGetValue(4, out var four) ? four : string.Empty;
                            await writer.WriteLineAsync(
                                $"* 1 FETCH (UID 1 RFC822.SIZE {Encoding.UTF8.GetByteCount(raw1)} " +
                                "BODYSTRUCTURE (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"utf-8\") NIL NIL \"7BIT\" 10 1 NIL NIL NIL NIL))\r\n" +
                                "* 2 FETCH (UID 2 RFC822.SIZE 300000 " +
                                "BODYSTRUCTURE (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"utf-8\") NIL NIL \"7BIT\" 10 1 NIL NIL NIL NIL))\r\n" +
                                "* 3 FETCH (UID 3 RFC822.SIZE 120 " +
                                "BODYSTRUCTURE (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"utf-8\") NIL NIL \"7BIT\" 10 1 NIL NIL NIL NIL \"ATTACHMENT\"))\r\n" +
                                $"* 4 FETCH (UID 4 RFC822.SIZE {Encoding.UTF8.GetByteCount(raw4)} " +
                                "BODYSTRUCTURE (\"TEXT\" \"PLAIN\" (\"CHARSET\" \"utf-8\") NIL NIL \"7BIT\" 10 1 NIL NIL NIL NIL))\r\n" +
                                $"{tag} OK FETCH completed")
                                .ConfigureAwait(false);
                        }
                        else if (upper.StartsWith("UID FETCH", StringComparison.Ordinal))
                        {
                            var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            var uid = int.Parse(parts[2]);
                            lock (BodyFetchUids)
                            {
                                BodyFetchUids.Add(uid);
                            }

                            var raw = _messages.TryGetValue(uid, out var message) ? message : string.Empty;
                            var bytes = Encoding.UTF8.GetBytes(raw);
                            await writer.WriteLineAsync(
                                $"* 1 FETCH (UID {uid} BODY[] {{{bytes.Length}}}")
                                .ConfigureAwait(false);
                            await writer.FlushAsync(_stop.Token).ConfigureAwait(false);
                            await stream.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(")\r\n"), _stop.Token)
                                .ConfigureAwait(false);
                            await stream.FlushAsync(_stop.Token).ConfigureAwait(false);
                            await writer.WriteLineAsync($"{tag} OK FETCH completed").ConfigureAwait(false);
                        }
                        else if (upper.StartsWith("LOGOUT", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync($"* BYE logging out\r\n{tag} OK LOGOUT completed")
                                .ConfigureAwait(false);
                            return;
                        }
                        else
                        {
                            await writer.WriteLineAsync($"{tag} OK completed").ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception)
                {
                    // Expected for shutdown.
                }
                finally
                {
                    reader?.Dispose();
                    writer?.Dispose();
                }
            }
        }

        private async Task<Stream> AcceptTlsAsync(Stream stream)
        {
            var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            }, _stop.Token).ConfigureAwait(false);
            TlsUpgraded = true;
            return ssl;
        }

        private static X509Certificate2 SelfSigned(out RSA rsa)
        {
            rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var ephemeral = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return new X509Certificate2(
                ephemeral.Export(X509ContentType.Pfx, "storyforge-test"),
                "storyforge-test",
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                _acceptLoop.Wait(TimeSpan.FromSeconds(1));
            }
            catch (Exception)
            {
                // Ignore server shutdown timing.
            }

            _certificate.Dispose();
            _rsa.Dispose();
            _stop.Dispose();
        }
    }
}
