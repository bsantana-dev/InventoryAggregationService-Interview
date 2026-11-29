using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Aggregation;
using InventoryAggregation.Core.Models;
using InventoryAggregation.Core.Services;
using Microsoft.Extensions.Time.Testing;
using static InventoryAggregation.Tests.TestSupport.Records;

namespace InventoryAggregation.Tests.Core;

public class SummaryServiceTests
{
    private sealed class StubSource(Func<InventoryDataset> produce) : IInventoryRecordSource
    {
        public int Calls;

        public async Task<InventoryDataset> GetAllRecordsAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(20, cancellationToken);
            return produce();
        }
    }

    private static InventoryDataset Dataset() => new(
        [Record(1, quantity: 2), Record(2, quantity: 0)],
        new IngestionReport(3, 1, 1, [new RejectedRecord(3, "price is negative (-1)")]));

    [Fact]
    public async Task Builds_statistics_from_dataset_and_report()
    {
        var clock = new FakeTimeProvider(BaseTime);
        var service = new InventorySummaryService(new StubSource(Dataset), new InventoryAggregator(new CategoryNormalizer()), clock);

        var summary = await service.GetSummaryAsync(CancellationToken.None);

        Assert.Equal(new InventorySummaryStatistics(
            SourceRecordCount: 3, AvailableRecordCount: 1, ExcludedZeroQuantityCount: 1,
            DuplicateRecordsRemoved: 1, RejectedRecordCount: 1, PagesFetched: 1), summary.Statistics);
        Assert.Equal(BaseTime, summary.GeneratedAt);
        Assert.Single(summary.RejectedRecords);
    }

    [Fact]
    public async Task Cache_serves_repeat_calls_until_expiry()
    {
        var clock = new FakeTimeProvider(BaseTime);
        var source = new StubSource(Dataset);
        var inner = new InventorySummaryService(source, new InventoryAggregator(new CategoryNormalizer()), clock);
        using var cached = new CachedInventorySummaryService(inner, clock, TimeSpan.FromMinutes(5));

        await cached.GetSummaryAsync(CancellationToken.None);
        await cached.GetSummaryAsync(CancellationToken.None);
        Assert.Equal(1, source.Calls);

        clock.Advance(TimeSpan.FromMinutes(5));
        await cached.GetSummaryAsync(CancellationToken.None);
        Assert.Equal(2, source.Calls);
    }

    [Fact]
    public async Task Cache_shares_one_upstream_fetch_between_concurrent_callers()
    {
        var clock = new FakeTimeProvider(BaseTime);
        var source = new StubSource(Dataset);
        var inner = new InventorySummaryService(source, new InventoryAggregator(new CategoryNormalizer()), clock);
        using var cached = new CachedInventorySummaryService(inner, clock, TimeSpan.FromMinutes(5));

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => cached.GetSummaryAsync(CancellationToken.None)));

        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task Cache_does_not_remember_failures()
    {
        var clock = new FakeTimeProvider(BaseTime);
        var fail = true;
        var source = new StubSource(() => fail
            ? throw new InventorySourceException(InventorySourceFailure.Unavailable, "down")
            : Dataset());
        var inner = new InventorySummaryService(source, new InventoryAggregator(new CategoryNormalizer()), clock);
        using var cached = new CachedInventorySummaryService(inner, clock, TimeSpan.FromMinutes(5));

        await Assert.ThrowsAsync<InventorySourceException>(() => cached.GetSummaryAsync(CancellationToken.None));
        fail = false;
        var summary = await cached.GetSummaryAsync(CancellationToken.None);

        Assert.Single(summary.Categories);
        Assert.Equal(2, source.Calls);
    }
}
