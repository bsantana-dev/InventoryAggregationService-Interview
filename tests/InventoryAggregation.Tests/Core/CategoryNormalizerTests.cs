using InventoryAggregation.Core.Aggregation;

namespace InventoryAggregation.Tests.Core;

public class CategoryNormalizerTests
{
    private readonly CategoryNormalizer _normalizer = new();

    [Theory]
    [InlineData("Electronics", "Electronics")]
    [InlineData("  electronics ", "Electronics")]
    [InlineData("ELECTRONICS", "Electronics")]
    [InlineData("  home & kitchen ", "Home & Kitchen")]
    [InlineData("HOME & KITCHEN", "Home & Kitchen")]
    [InlineData("Office   Supplies", "Office Supplies")]
    [InlineData("\toffice supplies\n", "Office Supplies")]
    public void Normalizes_case_and_whitespace(string raw, string expected) =>
        Assert.Equal(expected, _normalizer.Normalize(raw));
}
