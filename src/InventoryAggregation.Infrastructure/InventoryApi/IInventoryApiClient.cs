namespace InventoryAggregation.Infrastructure.InventoryApi;

/// <summary>
/// Thin wrapper over one call to GET /api/records. It knows HTTP and JSON; it does not know
/// about paging strategy or completeness. Every failure surfaces as InventorySourceException.
/// </summary>
public interface IInventoryApiClient
{
    Task<InventoryPageDto> GetPageAsync(int page, int pageSize, CancellationToken cancellationToken);
}
