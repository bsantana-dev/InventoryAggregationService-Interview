using System.Net;
using System.Text.Json;
using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static InventoryAggregation.Tests.TestSupport.Records;

namespace InventoryAggregation.Tests.Api;

public class InventoryEndpointTests
{
    private sealed class StubSummaryService(Func<InventorySummary> produce) : IInventorySummaryService
    {
        public Task<InventorySummary> GetSummaryAsync(CancellationToken cancellationToken) => Task.FromResult(produce());
    }

    private static HttpClient CreateClient(Func<InventorySummary> produce) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("InventoryApi:ApiKey", "test");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IInventorySummaryService>();
                services.AddSingleton<IInventorySummaryService>(new StubSummaryService(produce));
            });
        }).CreateClient();

    [Fact]
    public async Task Returns_categories_in_the_documented_shape()
    {
        var record = Record(1001, "Electronics", 149.99m, 12, name: "Thermal Receipt Printer") with
        {
            LastUpdated = new DateTimeOffset(2026, 10, 15, 12, 30, 0, TimeSpan.Zero),
        };
        var summary = new InventorySummary(
            [new CategorySummary("Electronics", 1799.88m, 1, record, [record])],
            new InventorySummaryStatistics(2, 1, 1, 0, 0, 1),
            [],
            BaseTime);
        using var client = CreateClient(() => summary);

        var response = await client.GetAsync("/api/inventory/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var category = json.RootElement.GetProperty("categories")[0];
        Assert.Equal("Electronics", category.GetProperty("category").GetString());
        Assert.Equal(1799.88m, category.GetProperty("totalInventoryValue").GetDecimal());
        Assert.Equal(1, category.GetProperty("availableRecordCount").GetInt32());
        Assert.Equal(1001, category.GetProperty("mostRecentlyUpdated").GetProperty("id").GetInt32());
        Assert.Equal("2026-10-15T12:30:00Z", category.GetProperty("mostRecentlyUpdated").GetProperty("lastUpdated").GetString());
        var item = category.GetProperty("items")[0];
        Assert.Equal(149.99m, item.GetProperty("price").GetDecimal());
        Assert.Equal(12, item.GetProperty("quantity").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("metadata").GetProperty("excludedZeroQuantityCount").GetInt32());
    }

    [Theory]
    [InlineData(InventorySourceFailure.Unavailable, HttpStatusCode.ServiceUnavailable)]
    [InlineData(InventorySourceFailure.Timeout, HttpStatusCode.GatewayTimeout)]
    [InlineData(InventorySourceFailure.Unauthorized, HttpStatusCode.BadGateway)]
    [InlineData(InventorySourceFailure.RequestRejected, HttpStatusCode.BadGateway)]
    [InlineData(InventorySourceFailure.InvalidResponse, HttpStatusCode.BadGateway)]
    [InlineData(InventorySourceFailure.InconsistentData, HttpStatusCode.BadGateway)]
    public async Task Upstream_failures_become_problem_details(InventorySourceFailure failure, HttpStatusCode expected)
    {
        using var client = CreateClient(() => throw new InventorySourceException(failure, "upstream said no"));

        var response = await client.GetAsync("/api/inventory/categories");

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("upstream said no", json.RootElement.GetProperty("detail").GetString());
        Assert.Equal(failure.ToString(), json.RootElement.GetProperty("failure").GetString());
    }

    [Fact]
    public async Task Unexpected_exceptions_become_a_generic_500_without_internals()
    {
        using var client = CreateClient(() => throw new InvalidOperationException("secret internal detail"));

        var response = await client.GetAsync("/api/inventory/categories");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("secret internal detail", body);
    }

    [Fact]
    public async Task Health_endpoint_responds()
    {
        using var client = CreateClient(() => throw new NotImplementedException());

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
