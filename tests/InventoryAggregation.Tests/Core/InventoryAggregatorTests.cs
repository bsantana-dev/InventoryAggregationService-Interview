using InventoryAggregation.Core.Aggregation;
using static InventoryAggregation.Tests.TestSupport.Records;

namespace InventoryAggregation.Tests.Core;

public class InventoryAggregatorTests
{
    private readonly InventoryAggregator _aggregator = new(new CategoryNormalizer());

    [Fact]
    public void Empty_input_produces_no_categories() =>
        Assert.Empty(_aggregator.Aggregate([]));

    [Fact]
    public void Excludes_zero_quantity_records_from_every_figure()
    {
        var result = _aggregator.Aggregate(
        [
            Record(1, price: 10m, quantity: 2, minutesAfterBase: 0),
            Record(2, price: 999m, quantity: 0, minutesAfterBase: 60), // newest, but not available
        ]);

        var category = Assert.Single(result);
        Assert.Equal(20m, category.TotalInventoryValue);
        Assert.Equal(1, category.AvailableRecordCount);
        Assert.Equal(1, category.MostRecentlyUpdated.Id);
        Assert.Equal([1], category.Items.Select(i => i.Id));
    }

    [Fact]
    public void Omits_categories_whose_records_all_have_zero_quantity()
    {
        var result = _aggregator.Aggregate(
        [
            Record(1, "Electronics", quantity: 1),
            Record(2, "Discontinued", quantity: 0),
            Record(3, " discontinued ", quantity: 0),
        ]);

        Assert.Equal(["Electronics"], result.Select(c => c.Category));
    }

    [Fact]
    public void Groups_differently_spelled_categories_together()
    {
        var result = _aggregator.Aggregate(
        [
            Record(1, "Outdoor"),
            Record(2, "  outdoor "),
            Record(3, "OUTDOOR"),
            Record(4, "Toys"),
        ]);

        Assert.Equal(["Outdoor", "Toys"], result.Select(c => c.Category));
        Assert.Equal(3, result[0].AvailableRecordCount);
        Assert.All(result[0].Items, i => Assert.Equal("Outdoor", i.Category));
    }

    [Fact]
    public void Total_value_is_sum_of_price_times_quantity_without_rounding_error()
    {
        var result = _aggregator.Aggregate(
        [
            Record(1, price: 149.99m, quantity: 12),
            Record(2, price: 0.1m, quantity: 3),
            Record(3, price: 0.2m, quantity: 1),
        ]);

        // 1799.88 + 0.3 + 0.2; with double this would not be exact.
        Assert.Equal(1800.38m, Assert.Single(result).TotalInventoryValue);
    }

    [Fact]
    public void Most_recently_updated_is_latest_timestamp()
    {
        var result = _aggregator.Aggregate(
        [
            Record(1, minutesAfterBase: 5),
            Record(2, minutesAfterBase: 30),
            Record(3, minutesAfterBase: 10),
        ]);

        Assert.Equal(2, Assert.Single(result).MostRecentlyUpdated.Id);
    }

    [Fact]
    public void Most_recently_updated_ties_are_broken_by_highest_id()
    {
        var result = _aggregator.Aggregate(
        [
            Record(7, minutesAfterBase: 30),
            Record(9, minutesAfterBase: 30),
            Record(8, minutesAfterBase: 30),
        ]);

        Assert.Equal(9, Assert.Single(result).MostRecentlyUpdated.Id);
    }

    [Fact]
    public void Compares_timestamps_as_instants_not_strings()
    {
        var plusTwo = new DateTimeOffset(2026, 10, 1, 13, 0, 0, TimeSpan.FromHours(2)); // 11:00Z
        var utc = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);             // 12:00Z

        var result = _aggregator.Aggregate(
        [
            Record(1) with { LastUpdated = plusTwo },
            Record(2) with { LastUpdated = utc },
        ]);

        Assert.Equal(2, Assert.Single(result).MostRecentlyUpdated.Id);
    }

    [Fact]
    public void Categories_and_items_are_ordered_deterministically()
    {
        var result = _aggregator.Aggregate(
        [
            Record(5, "Toys"),
            Record(3, "Electronics"),
            Record(1, "Toys"),
        ]);

        Assert.Equal(["Electronics", "Toys"], result.Select(c => c.Category));
        Assert.Equal([1, 5], result[1].Items.Select(i => i.Id));
    }
}
