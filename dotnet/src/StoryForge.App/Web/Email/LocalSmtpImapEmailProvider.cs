using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

/// <summary>
/// Bounded local SMTP/IMAP adapter. It uses only the .NET base class library,
/// enforces the operator allowlist and TLS, and never logs or returns secrets.
/// </summary>
internal sealed partial class LocalSmtpImapEmailProvider : IEmailProvider
{
    private readonly Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, System.Net.Security.SslPolicyErrors, bool>? _certificateOverride;
    private readonly Func<int, int>? _connectPortSelector;

    private readonly IReadOnlyList<string> _trustedAuthServIds;

    public LocalSmtpImapEmailProvider(
        Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, System.Net.Security.SslPolicyErrors, bool>? certificateOverride = null,
        Func<int, int>? connectPortSelector = null,
        IReadOnlyList<string>? trustedAuthServIds = null)
    {
        _certificateOverride = certificateOverride;
        // Test seam: maps the validated standard config ports to unprivileged
        // loopback servers. Production passes null and connects to the config port.
        _connectPortSelector = connectPortSelector;
        _trustedAuthServIds = trustedAuthServIds ?? [];
    }

    public string ProviderKind => EmailProviderKinds.LocalSmtpImap;

    public EmailProviderCapabilities Capabilities =>
        new(Verify: true, Send: true, Fetch: true, ReturnsProviderMessageId: true);

    public async Task<EmailProviderVerifyResult> VerifyAsync(
        EmailConnectionRecord connection,
        string secretJson,
        TimeSpan timeout,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        try
        {
            var config = LocalEmailConfigParser.Parse(connection);
            allowlist.Validate(config);
            var secret = LocalEmailConfigParser.ParseSecret(secretJson);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);
            using (var smtp = await OpenSmtpAsync(config, secret, linked.Token, _certificateOverride).ConfigureAwait(false))
            {
                await smtp.SendAsync("QUIT", linked.Token).ConfigureAwait(false);
            }

            using (var imap = await OpenImapAsync(config, secret, config.Folder ?? "INBOX", linked.Token, _certificateOverride)
                       .ConfigureAwait(false))
            {
                await imap.CommandAsync("LOGOUT", linked.Token).ConfigureAwait(false);
            }

            return new EmailProviderVerifyResult(
                true,
                null,
                null,
                secret.Username,
                ["send", "fetch", "verify", "plain_text_v1"]);
        }
        catch (EmailProviderFailure failure)
        {
            return new EmailProviderVerifyResult(false, failure.Code, failure.SafeMessage, null, []);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new EmailProviderVerifyResult(
                false, "provider.timeout", "The mail server did not respond in time.", null, []);
        }
        catch (EmailValidationException exception)
        {
            return new EmailProviderVerifyResult(false, "email.validation", exception.Message, null, []);
        }
        catch (Exception)
        {
            return new EmailProviderVerifyResult(
                false, "connection.unavailable", "The mail server could not be reached.", null, []);
        }
    }
}
