using System.Net.Http.Headers;
using System.Threading.RateLimiting;
using InventoryAggregation.Core.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace InventoryAggregation.Infrastructure.InventoryApi;

public static class InventoryApiServiceCollectionExtensions
{
    public const string ResiliencePipelineName = "inventory-api";

    /// <summary>
    /// Registers the Inventory API client (via IHttpClientFactory) with its resilience pipeline,
    /// and the paging record source that sits on top of it.
    /// Returns the client builder so tests (or hosts) can swap the primary handler.
    /// </summary>
    public static IHttpClientBuilder AddInventoryApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<InventoryApiOptions>()
            .Bind(configuration.GetSection(InventoryApiOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => o.BaseUrl is { IsAbsoluteUri: true }, "InventoryApi:BaseUrl must be an absolute URL.")
            .Validate(o => o.Resilience.AttemptTimeout > TimeSpan.Zero && o.Resilience.TotalRequestTimeout > TimeSpan.Zero,
                "InventoryApi:Resilience timeouts must be positive.")
            .ValidateOnStart();

        services.AddSingleton<InventoryApiRateLimiter>();
        services.AddTransient<IInventoryRecordSource, InventoryApiRecordSource>();

        var builder = services.AddHttpClient<IInventoryApiClient, InventoryApiClient>((sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<InventoryApiOptions>>().Value;
            client.BaseAddress = WithTrailingSlash(options.BaseUrl!);
            client.DefaultRequestHeaders.Add("X-Api-Key", options.ApiKey);
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // Time limits are owned by the resilience pipeline below, not by HttpClient.
            client.Timeout = Timeout.InfiniteTimeSpan;
        });

        // Order matters. Outermost first:
        //   total timeout  - caps one logical request including every retry and backoff
        //   retry          - 408/429/5xx/transport errors/attempt timeouts; honours Retry-After
        //   rate limiter   - every attempt (retries included) waits for a permit, so we stay under the upstream limit
        //   attempt timeout- caps a single HTTP attempt
        builder.AddResilienceHandler(ResiliencePipelineName, (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<InventoryApiOptions>>().Value.Resilience;

            pipeline.AddTimeout(options.TotalRequestTimeout);
            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = Math.Max(options.MaxRetryAttempts, 0),
                Delay = options.RetryBaseDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldRetryAfterHeader = true,
            });

            var limiter = context.ServiceProvider.GetRequiredService<InventoryApiRateLimiter>().Limiter;
            if (limiter is not null)
            {
                pipeline.AddRateLimiter(limiter);
            }

            pipeline.AddTimeout(options.AttemptTimeout);
        });

        return builder;
    }

    private static Uri WithTrailingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
}

/// <summary>
/// Owns the client-side rate limiter as a DI singleton, so every pipeline instance (and every
/// handler rotation by IHttpClientFactory) shares the same budget.
/// </summary>
public sealed class InventoryApiRateLimiter : IDisposable
{
    public InventoryApiRateLimiter(IOptions<InventoryApiOptions> options)
    {
        var o = options.Value.Resilience;
        if (!o.RateLimitEnabled)
        {
            return;
        }

        Limiter = new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = o.RateLimitPermits,
            Window = o.RateLimitWindow,
            SegmentsPerWindow = 10,
            QueueLimit = 1_000,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true,
        });
    }

    public RateLimiter? Limiter { get; }

    public void Dispose() => Limiter?.Dispose();
}
