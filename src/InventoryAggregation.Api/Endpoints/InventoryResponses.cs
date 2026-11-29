using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Api.Endpoints;

// Response contracts for our own endpoint, kept separate from the domain model so either can change
// without dragging the other along. DateTime (UTC kind) serialises with a trailing "Z", like the upstream API.

public sealed record InventorySummaryResponse(
    IReadOnlyList<CategoryResponse> Categories,
    SummaryMetadataResponse Metadata)
{
    public static InventorySummaryResponse From(InventorySummary summary) => new(
        summary.Categories.Select(CategoryResponse.From).ToList(),
        new SummaryMetadataResponse(
            summary.GeneratedAt.UtcDateTime,
            summary.Statistics.SourceRecordCount,
            summary.Statistics.AvailableRecordCount,
            summary.Statistics.ExcludedZeroQuantityCount,
            summary.Statistics.DuplicateRecordsRemoved,
            summary.Statistics.PagesFetched,
            summary.RejectedRecords.Select(r => new RejectedRecordResponse(r.Id, r.Reason)).ToList()));
}

public sealed record CategoryResponse(
    string Category,
    decimal TotalInventoryValue,
    int AvailableRecordCount,
    MostRecentlyUpdatedResponse MostRecentlyUpdated,
    IReadOnlyList<ItemResponse> Items)
{
    public static CategoryResponse From(CategorySummary c) => new(
        c.Category,
        c.TotalInventoryValue,
        c.AvailableRecordCount,
        new MostRecentlyUpdatedResponse(c.MostRecentlyUpdated.Id, c.MostRecentlyUpdated.Name, c.MostRecentlyUpdated.LastUpdated.UtcDateTime),
        c.Items.Select(i => new ItemResponse(i.Id, i.Name, i.Price, i.Quantity, i.LastUpdated.UtcDateTime)).ToList());
}

public sealed record MostRecentlyUpdatedResponse(int Id, string Name, DateTime LastUpdated);

public sealed record ItemResponse(int Id, string Name, decimal Price, int Quantity, DateTime LastUpdated);

public sealed record SummaryMetadataResponse(
    DateTime GeneratedAt,
    int SourceRecordCount,
    int AvailableRecordCount,
    int ExcludedZeroQuantityCount,
    int DuplicateRecordsRemoved,
    int PagesFetched,
    IReadOnlyList<RejectedRecordResponse> RejectedRecords);

public sealed record RejectedRecordResponse(int? Id, string Reason);
