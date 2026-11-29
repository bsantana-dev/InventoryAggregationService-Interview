using System.Text.Json.Serialization;

namespace InventoryAggregation.Infrastructure.InventoryApi;

// Wire contracts for GET /api/records. Everything is nullable on purpose: the API is not trusted,
// so a missing field must become a validation finding rather than a silent default of 0 or "".

public sealed record InventoryPageDto(
    [property: JsonPropertyName("records")] IReadOnlyList<InventoryRecordDto>? Records,
    [property: JsonPropertyName("page")] int? Page,
    [property: JsonPropertyName("pageSize")] int? PageSize,
    [property: JsonPropertyName("totalPages")] int? TotalPages,
    [property: JsonPropertyName("totalRecords")] int? TotalRecords);

public sealed record InventoryRecordDto(
    [property: JsonPropertyName("id")] int? Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("price")] decimal? Price,
    [property: JsonPropertyName("quantity")] int? Quantity,
    [property: JsonPropertyName("lastUpdated")] string? LastUpdated);
