using System.ComponentModel.DataAnnotations;

namespace InventoryAggregation.Infrastructure.InventoryApi;

/// <summary>Bound from the "InventoryApi" configuration section.</summary>
public sealed class InventoryApiOptions
{
    public const string SectionName = "InventoryApi";

    [Required]
    public Uri? BaseUrl { get; set; }

    /// <summary>Sent as the X-Api-Key header. Supply via user secrets or the InventoryApi__ApiKey environment variable.</summary>
    [Required(AllowEmptyStrings = false)]
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Records per page. The API accepts 1-25; larger pages mean fewer rate-limited calls.</summary>
    [Range(1, 25)]
    public int PageSize { get; set; } = 25;

    /// <summary>Hard stop so a misbehaving API (e.g. totalPages that never ends) cannot keep us paging forever.</summary>
    [Range(1, 100_000)]
    public int MaxPages { get; set; } = 1_000;

    /// <summary>
    /// How many times a single page is re-requested when a 200 response fails our consistency
    /// checks (unreadable body, wrong page echoed back, totals that changed, conflicting duplicates).
    /// This is separate from, and on top of, the HTTP-level retries.
    /// </summary>
    [Range(0, 10)]
    public int PageValidationRetries { get; set; } = 2;

    public InventoryApiResilienceOptions Resilience { get; set; } = new();
}

public sealed class InventoryApiResilienceOptions
{
    /// <summary>Timeout for one HTTP attempt.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Timeout for one logical request, including all retries and backoff delays.</summary>
    public TimeSpan TotalRequestTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Retries after the first attempt, for 408, 429, 5xx, transport errors and attempt timeouts.</summary>
    [Range(0, 20)]
    public int MaxRetryAttempts { get; set; } = 5;

    /// <summary>Base delay for exponential backoff with jitter. A Retry-After header, when present, wins.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Client-side rate limit, so we stay under the upstream limit instead of bouncing off it.
    /// The staging API answers 429 with "Rate limit of 5 requests per 10 seconds exceeded".
    /// The default window is 11 s, not 10 s: with exactly 10 s we still saw occasional 429s
    /// (clock skew and latency between our permit and the server's window), with 11 s none.
    /// </summary>
    public bool RateLimitEnabled { get; set; } = true;

    [Range(1, 10_000)]
    public int RateLimitPermits { get; set; } = 5;

    public TimeSpan RateLimitWindow { get; set; } = TimeSpan.FromSeconds(11);
}
