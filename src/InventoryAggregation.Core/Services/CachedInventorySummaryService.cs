using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Core.Services;

/// <summary>
/// Decorator that keeps the last successful summary for a configurable time.
/// The upstream dataset is static and rate limited (5 requests / 10 s observed), and one summary
/// costs one request per page, so recomputing it for every caller would be slow and would starve
/// concurrent callers. Concurrent cache misses share a single upstream fetch. Failures are never cached.
/// </summary>
public sealed class CachedInventorySummaryService(
    IInventorySummaryService inner,
    TimeProvider timeProvider,
    TimeSpan timeToLive) : IInventorySummaryService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (InventorySummary Summary, DateTimeOffset ExpiresAt)? _entry;

    public async Task<InventorySummary> GetSummaryAsync(CancellationToken cancellationToken)
    {
        if (TryGetFresh(out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have refreshed the cache while we waited for the gate.
            if (TryGetFresh(out cached))
            {
                return cached;
            }

            var summary = await inner.GetSummaryAsync(cancellationToken).ConfigureAwait(false);
            if (timeToLive > TimeSpan.Zero)
            {
                _entry = (summary, timeProvider.GetUtcNow() + timeToLive);
            }

            return summary;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryGetFresh(out InventorySummary summary)
    {
        var entry = _entry;
        if (entry is { } e && timeProvider.GetUtcNow() < e.ExpiresAt)
        {
            summary = e.Summary;
            return true;
        }

        summary = null!;
        return false;
    }

    public void Dispose() => _gate.Dispose();
}
