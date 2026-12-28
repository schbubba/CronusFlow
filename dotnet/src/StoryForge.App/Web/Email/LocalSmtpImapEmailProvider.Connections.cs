using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class LocalSmtpImapEmailProvider
{
    private async Task<SmtpConnection> OpenSmtpAsync(
        LocalEmailConfig config,
        LocalEmailSecret secret,
        CancellationToken cancellationToken,
        Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
    {
        var smtp = new SmtpConnection();
        try
        {
            await smtp.ConnectAsync(
                config.SmtpHost,
                _connectPortSelector?.Invoke(config.SmtpPort) ?? config.SmtpPort,
                implicitTls: config.TlsMode == "implicit",
                cancellationToken,
                certificateOverride).ConfigureAwait(false);
            var greeting = await smtp.ReadResponseAsync(cancellationToken).ConfigureAwait(false);
            if (greeting.Code != 220)
            {
                throw new EmailProviderFailure(
                    "connection.smtp_failed", "The SMTP server did not accept the connection.");
            }

            var ehloHost = config.FromAddress.Split('@').LastOrDefault() ?? "localhost";
            if (!config.TlsMode.Equals("implicit", StringComparison.Ordinal))
            {
                var ehlo = await smtp.SendAsync($"EHLO {ehloHost}", cancellationToken)
                    .ConfigureAwait(false);
                if (ehlo.Code != 250)
                {
                    throw new EmailProviderFailure(
                        "connection.smtp_failed", "The SMTP EHLO failed.");
                }

                var startTls = await smtp.SendAsync("STARTTLS", cancellationToken)
                    .ConfigureAwait(false);
                if (startTls.Code != 220)
                {
                    throw new EmailProviderFailure(
                        "connection.tls_required", "The SMTP server refused STARTTLS.");
                }

                await smtp.UpgradeToTlsAsync(config.SmtpHost, cancellationToken, certificateOverride).ConfigureAwait(false);
                var ehloTls = await smtp.SendAsync($"EHLO {ehloHost}", cancellationToken)
                    .ConfigureAwait(false);
                if (ehloTls.Code != 250)
                {
                    throw new EmailProviderFailure(
                        "connection.smtp_failed", "The SMTP EHLO after TLS failed.");
                }
            }

            var auth = await smtp.SendAsync("AUTH LOGIN", cancellationToken).ConfigureAwait(false);
            if (auth.Code != 334)
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The SMTP server refused authentication.");
            }

            var user = await smtp.SendAsync(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(secret.Username)),
                cancellationToken).ConfigureAwait(false);
            if (user.Code != 334)
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The SMTP authentication failed.");
            }

            var pass = await smtp.SendAsync(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(secret.SmtpPassword)),
                cancellationToken).ConfigureAwait(false);
            if (pass.Code != 235)
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The SMTP authentication failed.");
            }

            return smtp;
        }
        catch
        {
            smtp.Dispose();
            throw;
        }
    }

    private async Task<ImapConnection> OpenImapAsync(
        LocalEmailConfig config,
        LocalEmailSecret secret,
        string folder,
        CancellationToken cancellationToken,
        Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
    {
        var imap = new ImapConnection();
        try
        {
            await imap.ConnectAsync(
                config.ImapHost,
                _connectPortSelector?.Invoke(config.ImapPort) ?? config.ImapPort,
                implicitTls: config.TlsMode == "implicit",
                cancellationToken,
                certificateOverride).ConfigureAwait(false);
            var greeting = await imap.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (!greeting.StartsWith("* OK", StringComparison.OrdinalIgnoreCase))
            {
                throw new EmailProviderFailure(
                    "connection.imap_failed", "The IMAP server did not accept the connection.");
            }

            if (!config.TlsMode.Equals("implicit", StringComparison.Ordinal))
            {
                var startTls = await imap.CommandAsync("STARTTLS", cancellationToken)
                    .ConfigureAwait(false);
                if (startTls.Tagged.Code != "OK")
                {
                    throw new EmailProviderFailure(
                        "connection.tls_required", "The IMAP server refused STARTTLS.");
                }

                await imap.UpgradeToTlsAsync(config.ImapHost, cancellationToken, certificateOverride).ConfigureAwait(false);
            }

            var login = await imap.CommandAsync(
                $"LOGIN \"{EscapeImap(secret.Username)}\" \"{EscapeImap(secret.ImapPassword)}\"",
                cancellationToken).ConfigureAwait(false);
            if (login.Tagged.Code != "OK")
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The IMAP authentication failed.");
            }

            if (!EmailValidation.IsSafeOptionalId(folder) && folder.Any(char.IsControl))
            {
                throw new EmailProviderFailure(
                    "email.validation", "The IMAP folder is not valid.");
            }

            var select = await imap.CommandAsync(
                $"SELECT \"{EscapeImap(folder)}\"",
                cancellationToken).ConfigureAwait(false);
            if (select.Tagged.Code != "OK")
            {
                throw new EmailProviderFailure(
                    "connection.imap_failed", "The IMAP SELECT failed.");
            }

            var validity = 0;
            foreach (var line in select.Lines)
            {
                var marker = line.IndexOf("UIDVALIDITY", StringComparison.OrdinalIgnoreCase);
                if (marker >= 0)
                {
                    var rest = line[(marker + "UIDVALIDITY".Length)..]
                        .TrimStart(' ', ']');
                    var parts = rest.Split([' ', ']'], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && int.TryParse(parts[0], out var parsed))
                    {
                        validity = parsed;
                    }
                }
            }

            imap.UidValidity = validity;
            return imap;
        }
        catch
        {
            imap.Dispose();
            throw;
        }
    }

    private static string EscapeImap(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);

    private sealed class EmailProviderFailure(string code, string safeMessage) : Exception(safeMessage)
    {
        public string Code { get; } = code;

        public string SafeMessage { get; } = safeMessage;
    }

    private sealed class SslException(string message) : Exception(message);

    private sealed record SmtpResponse(int Code, string Text);

    private sealed class SmtpConnection : IDisposable
    {
        private TcpClient? _client;
        private Stream? _stream;

        public bool HandoffSent { get; set; }

        public int? SizeLimit { get; private set; }

        public async Task ConnectAsync(
            string host,
            int port,
            bool implicitTls,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            _client = new TcpClient();
            try
            {
                await _client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                throw new EmailProviderFailure(
                    "connection.unavailable", "The mail server could not be reached.");
            }

            _stream = _client.GetStream();
            if (implicitTls)
            {
                await UpgradeToTlsAsync(host, cancellationToken, certificateOverride).ConfigureAwait(false);
            }
        }

        public async Task UpgradeToTlsAsync(
            string host,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            try
            {
                var ssl = new SslStream(_stream!, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = certificateOverride is null
                        ? null
                        : (_, certificate, _, errors) =>
                            certificateOverride(certificate as System.Security.Cryptography.X509Certificates.X509Certificate2, errors),
                }, cancellationToken).ConfigureAwait(false);
                _stream = ssl;
            }
            catch (AuthenticationException)
            {
                throw new EmailProviderFailure(
                    "connection.tls_failed", "The mail server certificate could not be validated.");
            }
        }

        public async Task<SmtpResponse> SendAsync(string command, CancellationToken cancellationToken)
        {
            await WriteLineAsync(command, cancellationToken).ConfigureAwait(false);
            return await ReadResponseAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteLineAsync(string value, CancellationToken cancellationToken)
        {
            if (value.Any(character => character is '\r' or '\n'))
            {
                throw new EmailProviderFailure(
                    "email.validation", "SMTP command contains control characters.");
            }

            var bytes = Encoding.UTF8.GetBytes(value + "\r\n");
            await _stream!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteRawAsync(string value, CancellationToken cancellationToken)
        {
            HandoffSent = true;
            var bytes = Encoding.UTF8.GetBytes(value);
            await _stream!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<SmtpResponse> ReadResponseAsync(CancellationToken cancellationToken)
        {
            var lines = new List<string>();
            var code = 0;
            while (true)
            {
                var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line.Length < 3 || !int.TryParse(line[..3], out code))
                {
                    throw new EmailProviderFailure(
                        "connection.smtp_failed", "The SMTP server returned an invalid response.");
                }

                lines.Add(line.Length > 4 ? line[4..] : string.Empty);
                if (line.Length <= 3 || line[3] != '-')
                {
                    break;
                }
            }

            var text = string.Join(' ', lines);
            if (code == 250)
            {
                var sizeIndex = text.IndexOf("SIZE", StringComparison.OrdinalIgnoreCase);
                if (sizeIndex >= 0)
                {
                    var rest = text[(sizeIndex + 4)..].TrimStart();
                    var end = 0;
                    while (end < rest.Length && char.IsAsciiDigit(rest[end]))
                    {
                        end++;
                    }

                    if (end > 0 && int.TryParse(rest[..end], out var size))
                    {
                        SizeLimit = size;
                    }
                }
            }

            return new SmtpResponse(code, text);
        }

        private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
        {
            var buffer = new List<byte>();
            var single = new byte[1];
            while (buffer.Count <= 65536)
            {
                var read = await _stream!.ReadAsync(single, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The SMTP connection closed.");
                }

                if (single[0] == '\n')
                {
                    break;
                }

                if (single[0] != '\r')
                {
                    buffer.Add(single[0]);
                }
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _client?.Dispose();
        }
    }

    private sealed record ImapTagged(string Tag, string Code, string Text);

    private sealed record ImapResponse(
        ImapTagged Tagged,
        IReadOnlyList<string> Lines,
        IReadOnlyList<string> Literals);

    private sealed class ImapConnection : IDisposable
    {
        private TcpClient? _client;
        private Stream? _stream;
        private int _tag;

        public int UidValidity { get; set; }

        public async Task ConnectAsync(
            string host,
            int port,
            bool implicitTls,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            _client = new TcpClient();
            try
            {
                await _client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                throw new EmailProviderFailure(
                    "connection.unavailable", "The mail server could not be reached.");
            }

            _stream = _client.GetStream();
            if (implicitTls)
            {
                await UpgradeToTlsAsync(host, cancellationToken, certificateOverride).ConfigureAwait(false);
            }
        }

        public async Task UpgradeToTlsAsync(
            string host,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            try
            {
                var ssl = new SslStream(_stream!, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = certificateOverride is null
                        ? null
                        : (_, certificate, _, errors) =>
                            certificateOverride(certificate as System.Security.Cryptography.X509Certificates.X509Certificate2, errors),
                }, cancellationToken).ConfigureAwait(false);
                _stream = ssl;
            }
            catch (AuthenticationException)
            {
                throw new EmailProviderFailure(
                    "connection.tls_failed", "The mail server certificate could not be validated.");
            }
        }

        public async Task<ImapResponse> CommandAsync(
            string command,
            CancellationToken cancellationToken)
        {
            _tag++;
            var tag = $"A{_tag}";
            await WriteLineAsync($"{tag} {command}", cancellationToken).ConfigureAwait(false);
            return await ReadUntilTaggedAsync(tag, cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> SendAsync(string command, CancellationToken cancellationToken) =>
            (await CommandAsync(command, cancellationToken).ConfigureAwait(false)).Tagged.Code;

        public async Task<string> ReadLineAsync(CancellationToken cancellationToken)
        {
            var buffer = new List<byte>();
            var single = new byte[1];
            while (buffer.Count <= 1024 * 1024)
            {
                var read = await _stream!.ReadAsync(single, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The IMAP connection closed.");
                }

                if (single[0] == '\n')
                {
                    break;
                }

                if (single[0] != '\r')
                {
                    buffer.Add(single[0]);
                }
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        private async Task WriteLineAsync(string value, CancellationToken cancellationToken)
        {
            if (value.Any(character => character is '\r' or '\n'))
            {
                throw new EmailProviderFailure(
                    "email.validation", "IMAP command contains control characters.");
            }

            var bytes = Encoding.UTF8.GetBytes(value + "\r\n");
            await _stream!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<ImapResponse> ReadUntilTaggedAsync(
            string tag,
            CancellationToken cancellationToken)
        {
            var lines = new List<string>();
            var literals = new List<string>();
            while (true)
            {
                var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line.StartsWith(tag + " ", StringComparison.Ordinal))
                {
                    var rest = line[(tag.Length + 1)..];
                    var space = rest.IndexOf(' ');
                    var code = space < 0 ? rest : rest[..space];
                    var text = space < 0 ? string.Empty : rest[(space + 1)..];
                    return new ImapResponse(new ImapTagged(tag, code, text), lines, literals);
                }

                if (line.Length > 0 && line[^1] == '}')
                {
                    var open = line.LastIndexOf('{');
                    if (open >= 0
                        && int.TryParse(line[(open + 1)..^1], out var length)
                        && length >= 0 && length <= 4 * 1024 * 1024)
                    {
                        var bytes = new byte[length];
                        var read = 0;
                        while (read < length)
                        {
                            var count = await _stream!.ReadAsync(
                                bytes.AsMemory(read, length - read), cancellationToken)
                                .ConfigureAwait(false);
                            if (count == 0)
                            {
                                throw new IOException("The IMAP connection closed.");
                            }

                            read += count;
                        }

                        literals.Add(Encoding.UTF8.GetString(bytes));
                        // Consume the CRLF after the literal and any continuation line.
                        var trailing = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                        if (trailing.Length > 0)
                        {
                            lines.Add(line + trailing);
                        }

                        continue;
                    }
                }

                lines.Add(line);
            }
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _client?.Dispose();
        }
    }
}
