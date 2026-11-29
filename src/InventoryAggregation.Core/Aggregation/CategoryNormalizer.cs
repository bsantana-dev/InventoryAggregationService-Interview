using System.Globalization;
using System.Text.RegularExpressions;
using InventoryAggregation.Core.Abstractions;

namespace InventoryAggregation.Core.Aggregation;

/// <summary>
/// The upstream API spells the same category many ways ("Outdoor", "  outdoor ", "OUTDOOR").
/// We treat category names as case- and whitespace-insensitive: trim, collapse internal runs of
/// whitespace, then title-case using the invariant culture so the output does not depend on
/// the server's locale.
/// </summary>
public sealed partial class CategoryNormalizer : ICategoryNormalizer
{
    public string Normalize(string rawCategory)
    {
        ArgumentNullException.ThrowIfNull(rawCategory);
        var collapsed = Whitespace().Replace(rawCategory.Trim(), " ");
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(collapsed.ToLowerInvariant());
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
