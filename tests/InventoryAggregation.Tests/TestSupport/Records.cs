using InventoryAggregation.Core.Models;
using InventoryAggregation.Infrastructure.InventoryApi;

namespace InventoryAggregation.Tests.TestSupport;

internal static class Records
{
    public static readonly DateTimeOffset BaseTime = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

    public static InventoryRecord Record(int id, string category = "Electronics", decimal price = 10m, int quantity = 1, int minutesAfterBase = 0, string? name = null) =>
        new(id, name ?? $"Item {id}", category, price, quantity, BaseTime.AddMinutes(minutesAfterBase));

    public static InventoryRecordDto Dto(int id, string category = "Electronics", decimal price = 10m, int quantity = 1, string lastUpdated = "2026-10-01T00:00:00Z") =>
        new(id, $"Item {id}", category, price, quantity, lastUpdated);
}
