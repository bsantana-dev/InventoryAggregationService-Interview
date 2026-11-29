using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Core.Aggregation;

/// <summary>
/// Pure transformation from records to per-category summaries. No I/O, no clock, no HTTP.
/// </summary>
public sealed class InventoryAggregator(ICategoryNormalizer categoryNormalizer) : IInventoryAggregator
{
    public IReadOnlyList<CategorySummary> Aggregate(IEnumerable<InventoryRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        return records
            // Rule 1: zero-quantity records are not available stock and contribute to nothing.
            // Negative quantities never get this far (the source rejects them), but be defensive.
            .Where(r => r.Quantity > 0)
            .Select(r => r with { Category = categoryNormalizer.Normalize(r.Category) })
            .GroupBy(r => r.Category, StringComparer.Ordinal)
            .Select(BuildSummary)
            .OrderBy(s => s.Category, StringComparer.Ordinal)
            .ToList();
    }

    private static CategorySummary BuildSummary(IGrouping<string, InventoryRecord> group)
    {
        var items = group.OrderBy(r => r.Id).ToList();

        // Ties on lastUpdated are broken by the highest id, so the answer is deterministic.
        var mostRecent = items
            .OrderByDescending(r => r.LastUpdated)
            .ThenByDescending(r => r.Id)
            .First();

        return new CategorySummary(
            Category: group.Key,
            TotalInventoryValue: items.Sum(r => r.Price * r.Quantity),
            AvailableRecordCount: items.Count,
            MostRecentlyUpdated: mostRecent,
            Items: items);
    }
}
