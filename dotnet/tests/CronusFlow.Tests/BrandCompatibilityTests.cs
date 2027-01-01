using CronusFlow.App;
using CronusFlow.App.Compatibility;
using CronusFlow.App.UpdateCheck;
using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.Mcp;
using CronusFlow.App.Web.Settings;
using Microsoft.Extensions.Configuration;

namespace CronusFlow.Tests;

public sealed class BrandCompatibilityTests
{
    [Fact]
    public void Legacy_inference_section_binds_when_new_section_is_absent()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "http://127.0.0.1:8097",
                ["StoryForge:Inference:BearerToken"] = "legacy_key",
            })
            .Build();

        var options = AppSetup.BindInferenceOptions(configuration);

        Assert.Equal(new Uri("http://127.0.0.1:8097"), options.BaseAddress);
        Assert.Equal("legacy_key", options.BearerToken);
    }

    [Fact]
    public void New_inference_section_overrides_legacy_keys_per_setting()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Inference:BaseAddress"] = "http://127.0.0.1:8096",
                ["StoryForge:Inference:RequestTimeout"] = "00:00:20",
                ["CronusFlow:Inference:BaseAddress"] = "http://127.0.0.1:8099",
            })
            .Build();

        var options = AppSetup.BindInferenceOptions(configuration);

        Assert.Equal(new Uri("http://127.0.0.1:8099"), options.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(20), options.RequestTimeout);
    }

    [Fact]
    public void Legacy_and_new_audit_and_rate_limit_sections_bind_with_new_precedence()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Audit:RemoteUrl"] = "https://legacy-audit.example",
                ["StoryForge:RateLimiting:Enabled"] = "true",
                ["CronusFlow:RateLimiting:RequestsPerMinute"] = "42",
            })
            .Build();

        Assert.Equal("https://legacy-audit.example", AppSetup.BindAuditRemoteUrl(configuration));
        var rateLimits = AppSetup.BindRateLimitOptions(configuration);
        Assert.True(rateLimits.Enabled);
        Assert.Equal(42, rateLimits.RequestsPerMinute);

        var both = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:Audit:RemoteUrl"] = "https://legacy-audit.example",
                ["CronusFlow:Audit:RemoteUrl"] = "https://new-audit.example",
            })
            .Build();
        Assert.Equal("https://new-audit.example", AppSetup.BindAuditRemoteUrl(both));
    }

    [Fact]
    public void Legacy_calendar_update_backup_and_email_sections_stay_readable()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StoryForge:GoogleCalendar:Enabled"] = "true",
                ["StoryForge:GoogleCalendar:ClientId"] = "legacy-client",
                ["StoryForge:GoogleCalendar:RedirectUri"] = "http://127.0.0.1:5180/cli",
                ["StoryForge:Update:Channel"] = "beta",
                ["StoryForge:Backup:Enabled"] = "true",
                ["StoryForge:Email:Google:Enabled"] = "true",
                ["StoryForge:Email:Google:ClientId"] = "legacy-email-client",
                ["StoryForge:Email:Google:RedirectUri"] = "http://127.0.0.1:5180/email/callback",
            })
            .Build();

        var calendar = CalendarGoogleOptions.FromConfiguration(configuration, "secret");
        Assert.True(calendar.Enabled);
        Assert.Equal("legacy-client", calendar.ClientId);
        Assert.Equal("beta", UpdateCheckOptions.FromConfiguration(configuration).Channel);
        Assert.True(BackupPolicy.FromConfiguration(configuration).Enabled);
        var email = EmailOptions.FromConfiguration(configuration);
        Assert.True(email.Google.Enabled);
        Assert.Equal("legacy-email-client", email.Google.ClientId);
    }

    [Theory]
    [InlineData(AppSetup.InferenceSection)]
    [InlineData(AppSetup.RateLimitingSection)]
    [InlineData(AppSetup.AuditSection)]
    [InlineData(UpdateCheckOptions.SectionName)]
    [InlineData(CalendarGoogleOptions.Section)]
    [InlineData(EmailOptions.Section)]
    [InlineData(BackupPolicy.Section)]
    public void Every_brand_configuration_section_has_legacy_fallback_and_new_precedence(
        string section)
    {
        var legacySection = "StoryForge:" + section["CronusFlow:".Length..];
        var legacyOnly = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [legacySection + ":Probe"] = "legacy",
            })
            .Build();

        var wrapped = BrandConfiguration.Wrap(legacyOnly);
        Assert.Equal("legacy", wrapped[section + ":Probe"]);
        Assert.Equal("legacy", wrapped.GetSection(section)["Probe"]);

        var both = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [legacySection + ":Probe"] = "legacy",
                [section + ":Probe"] = "new",
            })
            .Build();
        Assert.Equal("new", BrandConfiguration.Wrap(both)[section + ":Probe"]);
        Assert.Equal("new", BrandConfiguration.Wrap(both).GetSection(section)["Probe"]);
    }

    [Fact]
    public void Backup_environment_accepts_legacy_and_prefers_new_name()
    {
        var names = new[]
        {
            "CRONUSFLOW__BACKUP__ENABLED",
            "STORYFORGE__BACKUP__ENABLED",
        };
        var previous = names.ToDictionary(
            name => name,
            Environment.GetEnvironmentVariable);
        try
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            Environment.SetEnvironmentVariable("STORYFORGE__BACKUP__ENABLED", "true");
            Assert.True(BackupPolicy.FromEnvironment().Enabled);

            Environment.SetEnvironmentVariable("CRONUSFLOW__BACKUP__ENABLED", "false");
            Assert.False(BackupPolicy.FromEnvironment().Enabled);
        }
        finally
        {
            foreach (var pair in previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }

    [Fact]
    public void Mcp_bridge_new_ca_bundle_overrides_legacy_environment_name()
    {
        var start = PythonMcpBridgeProcess.BuildStartInfo(
            "fake-python",
            "https://127.0.0.1:5180",
            "data",
            5555,
            "bridge-secret",
            new Dictionary<string, string?>
            {
                ["STORYFORGE_MCP_CA_BUNDLE"] = "/legacy/ca.crt",
                ["CRONUSFLOW_MCP_CA_BUNDLE"] = "/new/ca.crt",
            });

        Assert.Equal("/new/ca.crt", start.Environment["CRONUSFLOW_MCP_CA_BUNDLE"]);
        Assert.False(start.Environment.ContainsKey("STORYFORGE_MCP_CA_BUNDLE"));
    }

    [Fact]
    public void Update_configuration_accepts_legacy_and_prefers_new_environment_name()
    {
        var names = new[]
        {
            "CRONUSFLOW__UPDATE__CHANNEL",
            "STORYFORGE__UPDATE__CHANNEL",
        };
        var previous = names.ToDictionary(
            name => name,
            Environment.GetEnvironmentVariable);
        try
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            Environment.SetEnvironmentVariable("STORYFORGE__UPDATE__CHANNEL", "stable");
            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .Build();
            Assert.Equal("stable", UpdateCheckOptions.FromConfiguration(configuration).Channel);

            Environment.SetEnvironmentVariable("CRONUSFLOW__UPDATE__CHANNEL", "beta");
            configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .Build();
            Assert.Equal("beta", UpdateCheckOptions.FromConfiguration(configuration).Channel);
        }
        finally
        {
            foreach (var pair in previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }
}
