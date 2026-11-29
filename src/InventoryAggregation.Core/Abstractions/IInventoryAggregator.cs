using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Core.Abstractions;

public interface IInventoryAggregator
{
    IReadOnlyList<CategorySummary> Aggregate(IEnumerable<InventoryRecord> records);
}

public interface ICategoryNormalizer
{
    /// <summary>Returns the canonical display name for a raw category value.</summary>
    string Normalize(string rawCategory);
}

public interface IInventorySummaryService
{
    Task<InventorySummary> GetSummaryAsync(CancellationToken cancellationToken);
}
