using Microsoft.Extensions.DependencyInjection;
using StoryForge.Data;

namespace StoryForge.Calendar.Data;

/// <summary>Host composition registration for the Calendar module data layer.</summary>
public static class CalendarDataRegistration
{
    public static IServiceCollection AddCalendarData(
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
        var trustedScopes = CalendarModuleDatabase.CreateHostTrustedScopeSource();
        services.AddSingleton(trustedScopes);
        services.AddScoped<CalendarDbContext>(_ => CalendarModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<CalendarRepository>();
        services.AddScoped<ICalendarCalendarsRepository>(
            provider => provider.GetRequiredService<CalendarRepository>());
        services.AddScoped<ICalendarEventsRepository>(
            provider => provider.GetRequiredService<CalendarRepository>());
        services.AddScoped<ICalendarFeedsRepository>(
            provider => provider.GetRequiredService<CalendarRepository>());
        services.AddScoped<ICalendarSyncRepository>(
            provider => provider.GetRequiredService<CalendarRepository>());
        services.AddScoped<ICalendarReadQueries>(
            provider => provider.GetRequiredService<CalendarRepository>());
        services.AddScoped<ICalendarTransactionRunner, CalendarTransactionRunner>();
        services.AddSingleton<ICalendarStore>(_ => new CalendarStore(fullPath));
        return services;
    }
}
