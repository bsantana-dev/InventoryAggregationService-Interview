using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Core.Services;

/// <summary>Fetches the full dataset from the source and aggregates it.</summary>
public sealed class InventorySummaryService(
    IInventoryRecordSource source,
    IInventoryAggregator aggregator,
    TimeProvider timeProvider) : IInventorySummaryService
{
    public async Task<InventorySummary> GetSummaryAsync(CancellationToken cancellationToken)
    {
        var dataset = await source.GetAllRecordsAsync(cancellationToken).ConfigureAwait(false);
        var categories = aggregator.Aggregate(dataset.Records);

        var available = categories.Sum(c => c.AvailableRecordCount);
        var statistics = new InventorySummaryStatistics(
            SourceRecordCount: dataset.Records.Count + dataset.Report.RejectedRecords.Count,
            AvailableRecordCount: available,
            ExcludedZeroQuantityCount: dataset.Records.Count(r => r.Quantity == 0),
            DuplicateRecordsRemoved: dataset.Report.DuplicateRecordsRemoved,
            RejectedRecordCount: dataset.Report.RejectedRecords.Count,
            PagesFetched: dataset.Report.PagesFetched);

        return new InventorySummary(categories, statistics, dataset.Report.RejectedRecords, timeProvider.GetUtcNow());
    }
}
