using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Aggregation;
using InventoryAggregation.Core.Services;
using InventoryAggregation.Infrastructure.InventoryApi;

namespace InventoryAggregation.Api;

/// <summary>Composition root: the one place that knows which implementation backs which abstraction.</summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInventoryAggregation(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);

        // Business logic (no HTTP).
        services.AddSingleton<ICategoryNormalizer, CategoryNormalizer>();
        services.AddSingleton<IInventoryAggregator, InventoryAggregator>();
        services.AddTransient<InventorySummaryService>();

        // The endpoint talks to the cached decorator; the cache wraps the real service.
        var cacheTtl = configuration.GetValue("Inventory:CacheDuration", TimeSpan.FromMinutes(5));
        services.AddSingleton<IInventorySummaryService>(sp => new CachedInventorySummaryService(
            sp.GetRequiredService<InventorySummaryService>(),
            sp.GetRequiredService<TimeProvider>(),
            cacheTtl));

        // Upstream access (HTTP lives only here).
        services.AddInventoryApi(configuration);

        return services;
    }
}
