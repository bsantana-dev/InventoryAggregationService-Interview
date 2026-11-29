using System.Globalization;
using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Infrastructure.InventoryApi;

/// <summary>
/// Turns an untrusted wire record into a domain record, or explains why it cannot.
/// </summary>
public static class InventoryRecordValidator
{
    public static bool TryConvert(InventoryRecordDto dto, out InventoryRecord? record, out string? rejectionReason)
    {
        record = null;
        var problems = new List<string>();

        if (dto.Id is null) problems.Add("id is missing");
        if (string.IsNullOrWhiteSpace(dto.Name)) problems.Add("name is missing or blank");
        if (string.IsNullOrWhiteSpace(dto.Category)) problems.Add("category is missing or blank");

        if (dto.Price is null) problems.Add("price is missing");
        else if (dto.Price < 0) problems.Add($"price is negative ({dto.Price})");

        if (dto.Quantity is null) problems.Add("quantity is missing");
        else if (dto.Quantity < 0) problems.Add($"quantity is negative ({dto.Quantity})");

        DateTimeOffset lastUpdated = default;
        if (string.IsNullOrWhiteSpace(dto.LastUpdated))
        {
            problems.Add("lastUpdated is missing");
        }
        else if (!DateTimeOffset.TryParse(
                     dto.LastUpdated,
                     CultureInfo.InvariantCulture,
                     DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                     out lastUpdated))
        {
            problems.Add($"lastUpdated '{dto.LastUpdated}' is not a valid ISO 8601 timestamp");
        }

        if (problems.Count > 0)
        {
            rejectionReason = string.Join("; ", problems);
            return false;
        }

        record = new InventoryRecord(
            dto.Id!.Value,
            dto.Name!.Trim(),
            dto.Category!, // normalisation is a business rule and happens in the aggregator
            dto.Price!.Value,
            dto.Quantity!.Value,
            lastUpdated.ToUniversalTime());
        rejectionReason = null;
        return true;
    }
}
