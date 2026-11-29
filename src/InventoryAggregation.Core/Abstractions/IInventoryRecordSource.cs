using InventoryAggregation.Core.Models;

namespace InventoryAggregation.Core.Abstractions;

/// <summary>
/// Supplies the complete inventory dataset. Implementations must either return every record
/// or throw <see cref="InventorySourceException"/>; a partial dataset is never a valid result.
/// </summary>
public interface IInventoryRecordSource
{
    Task<InventoryDataset> GetAllRecordsAsync(CancellationToken cancellationToken);
}
