using System.Net;
using System.Text.Json;
using InventoryAggregation.Infrastructure.InventoryApi;
using InventoryAggregation.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace InventoryAggregation.Tests.Api;

/// <summary>
/// The whole application (endpoint, cache, aggregator, paging source, HTTP client and resilience
/// pipeline) against a fake upstream that misbehaves the way the staging API does.
/// </summary>
public class EndToEndTests
{
    private static HttpClient CreateClient(ScriptedHttpHandler upstream) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("InventoryApi:ApiKey", "test");
            builder.UseSetting("InventoryApi:PageSize", "2");
            builder.UseSetting("InventoryApi:Resilience:RetryBaseDelay", "00:00:00.001");
            builder.UseSetting("InventoryApi:Resilience:RateLimitEnabled", "false");
            builder.ConfigureTestServices(services =>
                services.AddHttpClient<IInventoryApiClient, InventoryApiClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => upstream));
        }).CreateClient();

    private static string Page(int page, string records) =>
        $$"""{"records":[{{records}}],"page":{{page}},"pageSize":2,"totalPages":2,"totalRecords":4}""";

    private static string Rec(int id, string category, decimal price, int quantity, string updated) =>
        $$"""{"id":{{id}},"name":"Item {{id}}","category":"{{category}}","price":{{price}},"quantity":{{quantity}},"lastUpdated":"{{updated}}"}""";

    [Fact]
    public async Task Aggregates_a_messy_paginated_upstream_correctly()
    {
        var upstream = new ScriptedHttpHandler()
            .Respond(HttpStatusCode.OK, Page(1, Rec(1, "Toys", 2.50m, 4, "2026-10-01T00:00:00Z") + "," + Rec(2, " toys ", 1m, 0, "2026-10-09T00:00:00Z")))
            .Respond(HttpStatusCode.TooManyRequests)
            .Respond(HttpStatusCode.InternalServerError)
            // page 2 repeats record 2 from page 1, like the staging API
            .Respond(HttpStatusCode.OK, Page(2, Rec(2, " toys ", 1m, 0, "2026-10-09T00:00:00Z") + "," + Rec(3, "TOYS", 10m, 1, "2026-10-05T00:00:00Z") + "," + Rec(4, "Outdoor", 5m, 2, "2026-10-02T00:00:00Z")));
        using var client = CreateClient(upstream);

        var response = await client.GetAsync("/api/inventory/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var categories = json.RootElement.GetProperty("categories");
        Assert.Equal(2, categories.GetArrayLength());

        var outdoor = categories[0];
        Assert.Equal("Outdoor", outdoor.GetProperty("category").GetString());
        Assert.Equal(10m, outdoor.GetProperty("totalInventoryValue").GetDecimal());

        var toys = categories[1];
        Assert.Equal("Toys", toys.GetProperty("category").GetString());
        Assert.Equal(20m, toys.GetProperty("totalInventoryValue").GetDecimal()); // 2.5*4 + 10*1; record 2 has qty 0
        Assert.Equal(2, toys.GetProperty("availableRecordCount").GetInt32());
        Assert.Equal(3, toys.GetProperty("mostRecentlyUpdated").GetProperty("id").GetInt32());

        var metadata = json.RootElement.GetProperty("metadata");
        Assert.Equal(1, metadata.GetProperty("duplicateRecordsRemoved").GetInt32());
        Assert.Equal(4, upstream.Requests.Count);
    }

    [Fact]
    public async Task Returns_503_problem_when_upstream_is_down()
    {
        var upstream = new ScriptedHttpHandler();
        for (var i = 0; i < 6; i++) upstream.Throw(new HttpRequestException("connection refused"));
        using var client = CreateClient(upstream);

        var response = await client.GetAsync("/api/inventory/categories");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Returns_502_problem_when_upstream_data_is_incomplete()
    {
        var upstream = new ScriptedHttpHandler()
            .Respond(HttpStatusCode.OK, Page(1, Rec(1, "Toys", 1m, 1, "2026-10-01T00:00:00Z") + "," + Rec(2, "Toys", 1m, 1, "2026-10-01T00:00:00Z")))
            .Respond(HttpStatusCode.OK, Page(2, Rec(3, "Toys", 1m, 1, "2026-10-01T00:00:00Z")))
            .Respond(HttpStatusCode.OK, Page(3, ""));
        using var client = CreateClient(upstream);

        var response = await client.GetAsync("/api/inventory/categories");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("totalRecords = 4", await response.Content.ReadAsStringAsync());
    }
}
