using Microsoft.Extensions.DependencyInjection;
using StoryForge.Data;

namespace StoryForge.Webhooks.Data;

/// <summary>Host composition registration for the Webhooks module data layer.</summary>
public static class WebhooksDataRegistration
{
    public static IServiceCollection AddWebhooksData(
        this IServiceCollection services,
        string databasePath)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var trustedScopes = WebhooksModuleDatabase.CreateHostTrustedScopeSource();
        services.AddSingleton(trustedScopes);
        services.AddScoped<WebhooksDbContext>(_ => WebhooksModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<WebhooksRepository>();
        services.AddScoped<IWebhooksSubscriptionRepository>(
            provider => provider.GetRequiredService<WebhooksRepository>());
        services.AddScoped<IWebhooksDeliveryRepository>(
            provider => provider.GetRequiredService<WebhooksRepository>());
        services.AddScoped<IWebhooksInboundRepository>(
            provider => provider.GetRequiredService<WebhooksRepository>());
        services.AddScoped<IWebhooksIdempotencyRepository>(
            provider => provider.GetRequiredService<WebhooksRepository>());
        services.AddScoped<IWebhooksReadQueries>(
            provider => provider.GetRequiredService<WebhooksRepository>());
        services.AddScoped<IWebhooksTransactionRunner, WebhooksTransactionRunner>();
        services.AddSingleton<IWebhooksStore>(_ => new WebhookStore(fullPath));
        return services;
    }
}
