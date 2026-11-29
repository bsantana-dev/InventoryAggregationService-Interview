using InventoryAggregation.Core.Abstractions;

namespace InventoryAggregation.Api.Endpoints;

public static class InventoryEndpoints
{
    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/inventory/categories", GetCategorySummaryAsync)
            .WithName("GetInventoryCategorySummary")
            .Produces<InventorySummaryResponse>()
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        return app;
    }

    internal static async Task<IResult> GetCategorySummaryAsync(
        IInventorySummaryService summaryService,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            var summary = await summaryService.GetSummaryAsync(cancellationToken);
            return TypedResults.Ok(InventorySummaryResponse.From(summary));
        }
        catch (InventorySourceException ex)
        {
            loggerFactory.CreateLogger(typeof(InventoryEndpoints))
                .LogError(ex, "Inventory summary unavailable ({Failure})", ex.Failure);
            return ToProblem(ex);
        }
    }

    /// <summary>
    /// Maps upstream failures to gateway-style status codes. The message is safe to expose (it never
    /// contains the API key) and tells the caller whether retrying later is likely to help.
    /// </summary>
    internal static IResult ToProblem(InventorySourceException ex)
    {
        var (status, title) = ex.Failure switch
        {
            InventorySourceFailure.Unavailable => (StatusCodes.Status503ServiceUnavailable, "Inventory API unavailable"),
            InventorySourceFailure.Timeout => (StatusCodes.Status504GatewayTimeout, "Inventory API timed out"),
            InventorySourceFailure.Unauthorized => (StatusCodes.Status502BadGateway, "Inventory API rejected our credentials"),
            InventorySourceFailure.RequestRejected => (StatusCodes.Status502BadGateway, "Inventory API rejected the request"),
            InventorySourceFailure.InvalidResponse => (StatusCodes.Status502BadGateway, "Inventory API returned an unreadable response"),
            InventorySourceFailure.InconsistentData => (StatusCodes.Status502BadGateway, "Inventory API returned incomplete or inconsistent data"),
            _ => (StatusCodes.Status502BadGateway, "Inventory API failure"),
        };

        return TypedResults.Problem(
            title: title,
            detail: ex.Message,
            statusCode: status,
            extensions: new Dictionary<string, object?> { ["failure"] = ex.Failure.ToString() });
    }
}
