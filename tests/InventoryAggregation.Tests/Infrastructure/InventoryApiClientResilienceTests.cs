using System.Diagnostics;
using System.Net;
using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Infrastructure.InventoryApi;
using InventoryAggregation.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace InventoryAggregation.Tests.Infrastructure;

/// <summary>
/// Exercises the real client registration (IHttpClientFactory + the production resilience pipeline),
/// with only the network replaced by a scripted handler and the delays shrunk.
/// </summary>
public class InventoryApiClientResilienceTests
{
    private const string ApiKey = "test-key-123";

    private static (IInventoryApiClient Client, ServiceProvider Provider) Build(
        ScriptedHttpHandler handler,
        int maxRetries = 3,
        bool rateLimit = false,
        int permits = 5,
        string window = "00:00:10",
        string attemptTimeout = "00:00:00.200",
        string totalTimeout = "00:00:05")
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["InventoryApi:BaseUrl"] = "https://inventory.test/base",
            ["InventoryApi:ApiKey"] = ApiKey,
            ["InventoryApi:Resilience:MaxRetryAttempts"] = maxRetries.ToString(),
            ["InventoryApi:Resilience:RetryBaseDelay"] = "00:00:00.001",
            ["InventoryApi:Resilience:AttemptTimeout"] = attemptTimeout,
            ["InventoryApi:Resilience:TotalRequestTimeout"] = totalTimeout,
            ["InventoryApi:Resilience:RateLimitEnabled"] = rateLimit.ToString(),
            ["InventoryApi:Resilience:RateLimitPermits"] = permits.ToString(),
            ["InventoryApi:Resilience:RateLimitWindow"] = window,
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInventoryApi(config).ConfigurePrimaryHttpMessageHandler(() => handler);
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IInventoryApiClient>(), provider);
    }

    private static async Task<InventorySourceException> Fails(Task task, InventorySourceFailure expected)
    {
        var ex = await Assert.ThrowsAsync<InventorySourceException>(() => task);
        Assert.Equal(expected, ex.Failure);
        return ex;
    }

    [Fact]
    public async Task Sends_api_key_header_and_paging_query_relative_to_base_url()
    {
        var handler = new ScriptedHttpHandler().Respond(HttpStatusCode.OK, ScriptedHttpHandler.PageJson(page: 2, pageSize: 25));
        var (client, provider) = Build(handler);
        using var _ = provider;

        var page = await client.GetPageAsync(2, 25, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://inventory.test/base/api/records?page=2&pageSize=25", request.RequestUri!.ToString());
        Assert.Equal(ApiKey, Assert.Single(request.Headers.GetValues("X-Api-Key")));
        Assert.Equal(149.99m, page.Records![0].Price);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    public async Task Retries_transient_status_codes_then_succeeds(HttpStatusCode transient)
    {
        var handler = new ScriptedHttpHandler()
            .Respond(transient)
            .Respond(transient)
            .Respond(HttpStatusCode.OK, ScriptedHttpHandler.PageJson());
        var (client, provider) = Build(handler);
        using var _ = provider;

        var page = await client.GetPageAsync(1, 25, CancellationToken.None);

        Assert.Single(page.Records!);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Gives_up_after_max_retries_on_persistent_server_errors()
    {
        var handler = new ScriptedHttpHandler();
        for (var i = 0; i < 4; i++) handler.Respond(HttpStatusCode.InternalServerError);
        var (client, provider) = Build(handler, maxRetries: 3);
        using var _ = provider;

        var ex = await Fails(client.GetPageAsync(1, 25, CancellationToken.None), InventorySourceFailure.Unavailable);

        Assert.Equal(4, handler.Requests.Count); // 1 attempt + 3 retries
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task Retries_transport_errors_then_reports_unavailable()
    {
        var handler = new ScriptedHttpHandler();
        for (var i = 0; i < 3; i++) handler.Throw(new HttpRequestException("connection refused"));
        var (client, provider) = Build(handler, maxRetries: 2);
        using var _ = provider;

        await Fails(client.GetPageAsync(1, 25, CancellationToken.None), InventorySourceFailure.Unavailable);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Recovers_from_a_transport_error()
    {
        var handler = new ScriptedHttpHandler()
            .Throw(new HttpRequestException("connection reset"))
            .Respond(HttpStatusCode.OK, ScriptedHttpHandler.PageJson());
        var (client, provider) = Build(handler);
        using var _ = provider;

        await client.GetPageAsync(1, 25, CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Hung_attempts_time_out_and_are_retried()
    {
        var handler = new ScriptedHttpHandler()
            .Hang()
            .Respond(HttpStatusCode.OK, ScriptedHttpHandler.PageJson());
        var (client, provider) = Build(handler, attemptTimeout: "00:00:00.100");
        using var _ = provider;

        await client.GetPageAsync(1, 25, CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Reports_timeout_when_every_attempt_hangs()
    {
        var handler = new ScriptedHttpHandler().Hang().Hang().Hang();
        var (client, provider) = Build(handler, maxRetries: 2, attemptTimeout: "00:00:00.050");
        using var _ = provider;

        await Fails(client.GetPageAsync(1, 25, CancellationToken.None), InventorySourceFailure.Timeout);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Total_timeout_caps_retries()
    {
        var handler = new ScriptedHttpHandler();
        for (var i = 0; i < 50; i++) handler.Hang();
        var (client, provider) = Build(handler, maxRetries: 20, attemptTimeout: "00:00:00.100", totalTimeout: "00:00:00.300");
        using var _ = provider;

        var sw = Stopwatch.StartNew();
        await Fails(client.GetPageAsync(1, 25, CancellationToken.None), InventorySourceFailure.Timeout);

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        Assert.InRange(handler.Requests.Count, 1, 5);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, InventorySourceFailure.RequestRejected)]
    [InlineData(HttpStatusCode.NotFound, InventorySourceFailure.RequestRejected)]
    [InlineData(HttpStatusCode.Unauthorized, InventorySourceFailure.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, InventorySourceFailure.Unauthorized)]
    public async Task Does_not_retry_client_errors(HttpStatusCode status, InventorySourceFailure expected)
    {
        var handler = new ScriptedHttpHandler().Respond(status, """{"title":"nope"}""");
        var (client, provider) = Build(handler);
        using var _ = provider;

        await Fails(client.GetPageAsync(1, 25, CancellationToken.None), expected);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"records": "oops"}""")]
    [InlineData("""{"records":[{"id":"abc"}]}""")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Reports_unreadable_bodies_as_invalid_response(string body)
    {
        var handler = new ScriptedHttpHandler().Respond(HttpStatusCode.OK, body);
        var (client, provider) = Build(handler);
        using var _ = provider;

        await Fails(client.GetPageAsync(1, 25, CancellationToken.None), InventorySourceFailure.InvalidResponse);
    }

    [Fact]
    public async Task Reports_non_json_content_as_invalid_response()
    {
        var handler = new ScriptedHttpHandler().Respond(HttpStatusCode.OK, "<html>maintenance</html>",
            r => r.Content.Headers.ContentType = new("text/html"));
        var (client, provider) = Build(handler);
        using var _ = provider;

        await Fails(client.GetPageAsync(1, 25, CancellationToken.None), InventorySourceFailure.InvalidResponse);
    }

    [Fact]
    public async Task Honours_retry_after_on_429()
    {
        var handler = new ScriptedHttpHandler()
            .Respond(HttpStatusCode.TooManyRequests, configure: r => r.Headers.RetryAfter = new(TimeSpan.FromSeconds(1)))
            .Respond(HttpStatusCode.OK, ScriptedHttpHandler.PageJson());
        var (client, provider) = Build(handler);
        using var _ = provider;

        await client.GetPageAsync(1, 25, CancellationToken.None);

        var gap = handler.RequestTimes[1] - handler.RequestTimes[0];
        Assert.True(gap >= TimeSpan.FromMilliseconds(900), $"retried after only {gap.TotalMilliseconds} ms");
    }

    [Fact]
    public async Task Client_side_rate_limiter_spaces_out_requests()
    {
        var handler = new ScriptedHttpHandler();
        for (var i = 0; i < 3; i++) handler.Respond(HttpStatusCode.OK, ScriptedHttpHandler.PageJson());
        var (client, provider) = Build(handler, rateLimit: true, permits: 2, window: "00:00:00.500");
        using var _ = provider;

        for (var i = 1; i <= 3; i++) await client.GetPageAsync(i, 25, CancellationToken.None);

        var gap = handler.RequestTimes[2] - handler.RequestTimes[0];
        Assert.True(gap >= TimeSpan.FromMilliseconds(400), $"third request only {gap.TotalMilliseconds} ms after the first");
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_an_upstream_failure()
    {
        var handler = new ScriptedHttpHandler().Hang();
        var (client, provider) = Build(handler, attemptTimeout: "00:00:05");
        using var _ = provider;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetPageAsync(1, 25, cts.Token));
    }
}
