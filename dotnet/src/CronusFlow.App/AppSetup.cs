using InferencePlatform.Contracts;
using Microsoft.Extensions.Configuration;
using CronusFlow.App.Compatibility;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Calendar;
using CronusFlow.Core.Compatibility;

namespace CronusFlow.App;

/// <summary>Composition settings shared by the host and its tests.</summary>
public static class AppSetup
{
    /// <summary>Configuration section that feeds <see cref="InferenceServiceOptions"/>.</summary>
    public const string InferenceSection = "CronusFlow:Inference";

    /// <summary>Configuration section that feeds <see cref="HostRateLimitOptions"/>.</summary>
    public const string RateLimitingSection = "CronusFlow:RateLimiting";

    /// <summary>Configuration section for optional remote audit listener settings.</summary>
    public const string AuditSection = "CronusFlow:Audit";

    /// <summary>Configuration section for optional hosted identity routes and OIDC providers.</summary>
    public const string HostedIdentitySection = "CronusFlow:HostedIdentity";

    /// <summary>
    /// Binds the inference connection settings and validates them, so a bad
    /// address fails at startup instead of on the first step.
    /// </summary>
    public static InferenceServiceOptions BindInferenceOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new InferenceServiceOptions();
        BrandConfiguration.Wrap(configuration).GetSection(InferenceSection).Bind(options);
        options.Validate();
        return options;
    }

    /// <summary>Binds and validates the general host API rate limit settings.</summary>
    public static HostRateLimitOptions BindRateLimitOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new HostRateLimitOptions();
        BrandConfiguration.Wrap(configuration).GetSection(RateLimitingSection).Bind(options);
        if (options.Enabled)
        {
            options.Validate();
        }

        return options;
    }

    /// <summary>
    /// Binds and validates Google Calendar settings. Non-secret settings come
    /// from the configuration section; the client secret comes only from the
    /// process environment. Command-line flags override non-secret values.
    /// </summary>
    public static CalendarGoogleOptions BindGoogleCalendarOptions(
        IConfiguration configuration,
        CalendarGoogleOptions? commandLine = null,
        string? clientSecret = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = CalendarGoogleOptions.FromConfiguration(
            configuration,
            clientSecret ?? BrandEnvironment.Get(
                CalendarGoogleOptions.ClientSecretEnvironmentVariable));
        if (commandLine is not null)
        {
            options = options with
            {
                Enabled = options.Enabled || commandLine.Enabled,
                TwoWayEnabled = options.TwoWayEnabled || commandLine.TwoWayEnabled,
                ClientId = string.IsNullOrWhiteSpace(commandLine.ClientId)
                    ? options.ClientId
                    : commandLine.ClientId,
                RedirectUri = string.IsNullOrWhiteSpace(commandLine.RedirectUri)
                    ? options.RedirectUri
                    : commandLine.RedirectUri,
            };
        }

        return options.Validate();
    }

    /// <summary>Binds and validates the hosted identity composition settings.</summary>
    public static HostedIdentityOptions BindHostedIdentityOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new HostedIdentityOptions();
        BrandConfiguration.Wrap(configuration).GetSection(HostedIdentitySection).Bind(options);
        options.Validate();
        return options;
    }

    /// <summary>Reads the optional public HTTPS URL for the remote audit listener.</summary>
    public static string? BindAuditRemoteUrl(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = BrandConfiguration.Wrap(configuration)[$"{AuditSection}:RemoteUrl"];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
