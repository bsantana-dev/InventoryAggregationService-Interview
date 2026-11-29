using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Infrastructure.InventoryApi;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static InventoryAggregation.Tests.TestSupport.Records;

namespace InventoryAggregation.Tests.Infrastructure;

/// <summary>Paging and completeness rules, tested against a scripted fake client (no HTTP).</summary>
public class InventoryApiRecordSourceTests
{
    private const int PageSize = 3;

    /// <summary>Answers each page with the next scripted response, repeating the last one once the script runs out.</summary>
    private sealed class ScriptedClient : IInventoryApiClient
    {
        private readonly Dictionary<int, Queue<Func<InventoryPageDto>>> _script = new();
        private (int Pages, int Records) _lastTotals;
        public List<int> Requests { get; } = [];

        public ScriptedClient On(int page, params Func<InventoryPageDto>[] responses)
        {
            _script[page] = new Queue<Func<InventoryPageDto>>(responses);
            return this;
        }

        public Task<InventoryPageDto> GetPageAsync(int page, int pageSize, CancellationToken cancellationToken)
        {
            Requests.Add(page);
            if (!_script.TryGetValue(page, out var queue))
            {
                // Unscripted pages behave like the real API past the end: empty, same totals.
                return Task.FromResult(Page(page, [], _lastTotals.Pages, _lastTotals.Records));
            }

            var next = (queue.Count > 1 ? queue.Dequeue() : queue.Peek())();
            _lastTotals = (next.TotalPages ?? 0, next.TotalRecords ?? 0);
            return Task.FromResult(next);
        }
    }

    private static InventoryPageDto Page(int page, InventoryRecordDto[] records, int totalPages, int totalRecords, int pageSize = PageSize) =>
        new(records, page, pageSize, totalPages, totalRecords);

    private static InventoryApiRecordSource Source(IInventoryApiClient client, int retries = 2, int maxPages = 100) =>
        new(client, Options.Create(new InventoryApiOptions
        {
            BaseUrl = new Uri("https://example.test/"),
            ApiKey = "test",
            PageSize = PageSize,
            PageValidationRetries = retries,
            MaxPages = maxPages,
        }), NullLogger<InventoryApiRecordSource>.Instance);

    private static Task<InventorySourceException> AssertInconsistent(Task task) =>
        Assert.ThrowsAsync<InventorySourceException>(() => task).ContinueWith(t =>
        {
            Assert.Equal(InventorySourceFailure.InconsistentData, t.Result.Failure);
            return t.Result;
        });

    [Fact]
    public async Task Reads_every_page()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 3, 7))
            .On(2, () => Page(2, [Dto(4), Dto(5), Dto(6)], 3, 7))
            .On(3, () => Page(3, [Dto(7)], 3, 7));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7], dataset.Records.Select(r => r.Id));
        Assert.Equal([1, 2, 3], client.Requests);
        Assert.Equal(3, dataset.Report.PagesFetched);
    }

    [Fact]
    public async Task Drops_identical_records_repeated_across_page_boundaries()
    {
        // This is what the staging API actually does: the last record of a page reappears on the next one.
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 5))
            .On(2, () => Page(2, [Dto(3), Dto(4), Dto(5)], 2, 5));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal([1, 2, 3, 4, 5], dataset.Records.Select(r => r.Id));
        Assert.Equal(1, dataset.Report.DuplicateRecordsRemoved);
    }

    [Fact]
    public async Task Fails_when_a_duplicate_id_has_different_content()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3, quantity: 5)], 2, 4))
            .On(2, () => Page(2, [Dto(3, quantity: 6), Dto(4)], 2, 4));

        var ex = await AssertInconsistent(Source(client).GetAllRecordsAsync(CancellationToken.None));

        Assert.Contains("record id 3", ex.Message);
        Assert.Equal([1, 2, 2, 2], client.Requests); // page 2 retried twice before giving up
    }

    [Fact]
    public async Task Fails_when_fewer_distinct_records_than_totalRecords()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 6))
            .On(2, () => Page(2, [Dto(4), Dto(5)], 2, 6));

        var ex = await AssertInconsistent(Source(client).GetAllRecordsAsync(CancellationToken.None));

        Assert.Contains("5 distinct records", ex.Message);
        Assert.Contains("totalRecords = 6", ex.Message);
    }

    [Fact]
    public async Task Fails_when_more_distinct_records_than_totalRecords()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 4))
            .On(2, () => Page(2, [Dto(4), Dto(5)], 2, 4));

        await AssertInconsistent(Source(client).GetAllRecordsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Keeps_reading_past_an_under_reported_totalPages_until_complete()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 1, 5))
            .On(2, () => Page(2, [Dto(4), Dto(5)], 1, 5));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal(5, dataset.Records.Count);
        Assert.Equal([1, 2], client.Requests);
    }

    [Fact]
    public async Task Stops_reading_past_declared_end_at_first_empty_page()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 1, 5))
            .On(2, () => Page(2, [], 1, 5));

        await AssertInconsistent(Source(client).GetAllRecordsAsync(CancellationToken.None));
        Assert.Equal([1, 2], client.Requests);
    }

    [Fact]
    public async Task Respects_MaxPages()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 1000, 3000))
            .On(2, () => Page(2, [Dto(4), Dto(5), Dto(6)], 1000, 3000));

        var ex = await AssertInconsistent(Source(client, maxPages: 2).GetAllRecordsAsync(CancellationToken.None));
        Assert.Contains("MaxPages", ex.Message);
    }

    [Fact]
    public async Task Retries_a_page_whose_totals_changed_and_accepts_a_good_retry()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 4))
            .On(2, () => Page(2, [Dto(4)], 9, 99), () => Page(2, [Dto(4)], 2, 4));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal(4, dataset.Records.Count);
        Assert.Equal([1, 2, 2], client.Requests);
    }

    [Fact]
    public async Task Fails_when_totals_keep_changing()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 4))
            .On(2, () => Page(2, [Dto(4)], 3, 7));

        var ex = await AssertInconsistent(Source(client).GetAllRecordsAsync(CancellationToken.None));
        Assert.Contains("totals changed", ex.Message);
    }

    [Fact]
    public async Task Retries_when_response_is_for_a_different_page()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 4))
            .On(2, () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 4), () => Page(2, [Dto(4)], 2, 4));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal(4, dataset.Records.Count);
    }

    [Fact]
    public async Task Retries_when_response_has_wrong_page_size()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1), Dto(2), Dto(3)], 1, 3, pageSize: 20), () => Page(1, [Dto(1), Dto(2), Dto(3)], 1, 3));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal(3, dataset.Records.Count);
        Assert.Equal([1, 1], client.Requests);
    }

    [Fact]
    public async Task Retries_a_short_middle_page_then_uses_the_full_retry()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1, [Dto(1)], 2, 4), () => Page(1, [Dto(1), Dto(2), Dto(3)], 2, 4))
            .On(2, () => Page(2, [Dto(4)], 2, 4));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal(4, dataset.Records.Count);
        Assert.Equal([1, 1, 2], client.Requests);
    }

    [Fact]
    public async Task Retries_missing_metadata_then_fails()
    {
        var client = new ScriptedClient()
            .On(1, () => new InventoryPageDto(null, 1, PageSize, 1, 1));

        var ex = await AssertInconsistent(Source(client, retries: 1).GetAllRecordsAsync(CancellationToken.None));
        Assert.Contains("records", ex.Message);
        Assert.Equal([1, 1], client.Requests);
    }

    [Fact]
    public async Task Retries_unreadable_body_then_succeeds()
    {
        var calls = 0;
        var client = new DelegateClient(page => ++calls == 1
            ? throw new InventorySourceException(InventorySourceFailure.InvalidResponse, "malformed JSON")
            : Page(page, [Dto(1)], 1, 1));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Single(dataset.Records);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Does_not_swallow_transport_failures_from_the_client()
    {
        var client = new DelegateClient(_ => throw new InventorySourceException(InventorySourceFailure.Unavailable, "down"));

        var ex = await Assert.ThrowsAsync<InventorySourceException>(() => Source(client).GetAllRecordsAsync(CancellationToken.None));
        Assert.Equal(InventorySourceFailure.Unavailable, ex.Failure);
    }

    [Fact]
    public async Task Rejects_invalid_records_but_still_counts_them_towards_completeness()
    {
        var client = new ScriptedClient()
            .On(1, () => Page(1,
            [
                Dto(1),
                Dto(2, price: -5m),
                Dto(3) with { LastUpdated = "yesterday" },
                Dto(4) with { Category = "   " },
                new InventoryRecordDto(null, "No id", "Toys", 1m, 1, "2026-10-01T00:00:00Z"),
            ], 1, 5, pageSize: PageSize));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal([1], dataset.Records.Select(r => r.Id));
        Assert.Equal([2, 3, 4, null], dataset.Report.RejectedRecords.Select(r => r.Id));
        Assert.Contains("price is negative", dataset.Report.RejectedRecords[0].Reason);
        Assert.Contains("lastUpdated", dataset.Report.RejectedRecords[1].Reason);
    }

    [Fact]
    public async Task Empty_dataset_is_valid()
    {
        var client = new ScriptedClient().On(1, () => Page(1, [], 0, 0));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Empty(dataset.Records);
        Assert.Equal([1], client.Requests);
    }

    [Fact]
    public async Task Converts_timestamps_to_utc()
    {
        var client = new ScriptedClient().On(1, () => Page(1, [Dto(1, lastUpdated: "2026-10-01T14:30:00+02:00")], 1, 1));

        var dataset = await Source(client).GetAllRecordsAsync(CancellationToken.None);

        Assert.Equal(new DateTimeOffset(2026, 10, 1, 12, 30, 0, TimeSpan.Zero), dataset.Records[0].LastUpdated);
        Assert.Equal(TimeSpan.Zero, dataset.Records[0].LastUpdated.Offset);
    }

    private sealed class DelegateClient(Func<int, InventoryPageDto> respond) : IInventoryApiClient
    {
        public Task<InventoryPageDto> GetPageAsync(int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult(respond(page));
    }
}
