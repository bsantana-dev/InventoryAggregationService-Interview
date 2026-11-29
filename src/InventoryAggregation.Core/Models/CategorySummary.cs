namespace InventoryAggregation.Core.Models;

public sealed record CategorySummary(
    string Category,
    decimal TotalInventoryValue,
    int AvailableRecordCount,
    InventoryRecord MostRecentlyUpdated,
    IReadOnlyList<InventoryRecord> Items);

public sealed record InventorySummary(
    IReadOnlyList<CategorySummary> Categories,
    InventorySummaryStatistics Statistics,
    IReadOnlyList<RejectedRecord> RejectedRecords,
    DateTimeOffset GeneratedAt);

public sealed record InventorySummaryStatistics(
    int SourceRecordCount,
    int AvailableRecordCount,
    int ExcludedZeroQuantityCount,
    int DuplicateRecordsRemoved,
    int RejectedRecordCount,
    int PagesFetched);
