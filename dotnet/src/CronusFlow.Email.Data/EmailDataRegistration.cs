using Microsoft.Extensions.DependencyInjection;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

/// <summary>Host composition registration for the Email module data layer.</summary>
public static class EmailDataRegistration
{
    public static IServiceCollection AddEmailData(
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
        var trustedScopes = EmailModuleDatabase.CreateHostTrustedScopeSource();
        services.AddSingleton(trustedScopes);
        services.AddScoped<EmailDbContext>(_ => EmailModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<EmailRepository>();
        services.AddScoped<IEmailConnectionRepository>(
            provider => provider.GetRequiredService<EmailRepository>());
        services.AddScoped<IEmailWorkflowRepository>(
            provider => provider.GetRequiredService<EmailRepository>());
        services.AddScoped<IEmailInboundRepository>(
            provider => provider.GetRequiredService<EmailRepository>());
        services.AddScoped<IEmailIdempotencyRepository>(
            provider => provider.GetRequiredService<EmailRepository>());
        services.AddScoped<IEmailReadQueries>(
            provider => provider.GetRequiredService<EmailRepository>());
        services.AddScoped<IEmailTransactionRunner, EmailTransactionRunner>();
        services.AddSingleton<IEmailStore>(_ => new EmailStore(fullPath));
        return services;
    }
}
