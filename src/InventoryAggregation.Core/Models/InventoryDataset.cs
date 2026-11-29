namespace InventoryAggregation.Core.Models;

/// <summary>
/// The complete set of records retrieved from a source, plus a report of what the
/// source had to do to produce it (duplicates dropped, records rejected, pages read).
/// </summary>
public sealed record InventoryDataset(
    IReadOnlyList<InventoryRecord> Records,
    IngestionReport Report);

public sealed record IngestionReport(
    int ReportedTotalRecords,
    int PagesFetched,
    int DuplicateRecordsRemoved,
    IReadOnlyList<RejectedRecord> RejectedRecords)
{
    public static IngestionReport Empty { get; } = new(0, 0, 0, []);
}

/// <summary>A record that arrived but failed validation, and was excluded from every figure.</summary>
public sealed record RejectedRecord(int? Id, string Reason);
