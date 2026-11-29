namespace InventoryAggregation.Core.Models;

/// <summary>
/// A validated inventory record as the business logic sees it. Where it came from
/// (HTTP, a file, a test) is deliberately not represented here.
/// </summary>
public sealed record InventoryRecord(
    int Id,
    string Name,
    string Category,
    decimal Price,
    int Quantity,
    DateTimeOffset LastUpdated);
