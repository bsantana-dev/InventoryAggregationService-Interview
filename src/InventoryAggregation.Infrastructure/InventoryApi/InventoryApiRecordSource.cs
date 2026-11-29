using InventoryAggregation.Core.Abstractions;
using InventoryAggregation.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace InventoryAggregation.Infrastructure.InventoryApi;

/// <summary>
/// Reads every page of GET /api/records and proves the result is complete before handing it on.
///
/// What it checks (each 200 response is treated as a claim, not a fact):
/// <list type="bullet">
/// <item>the page echoes back the page number and page size we asked for;</item>
/// <item>totalPages/totalRecords stay the same on every page (the dataset is documented as static);</item>
/// <item>a record id that appears twice has identical content both times (the staging API repeats the
///       last record of one page at the top of the next; identical repeats are dropped, conflicting
///       ones are an error);</item>
/// <item>a page before the last one is not short (retried, since it suggests a truncated response);</item>
/// <item>at the end, the number of distinct records equals totalRecords. If it is short after the
///       declared last page, we keep reading until an empty page in case totalPages was under-reported.</item>
/// </list>
/// A page that fails a check is re-requested up to <see cref="InventoryApiOptions.PageValidationRetries"/>
/// times. Anything still wrong becomes <see cref="InventorySourceFailure.InconsistentData"/>: we would rather
/// return an error than a total computed from an incomplete dataset.
/// </summary>
public sealed partial class InventoryApiRecordSource(
    IInventoryApiClient client,
    IOptions<InventoryApiOptions> options,
    ILogger<InventoryApiRecordSource> logger) : IInventoryRecordSource
{
    private readonly InventoryApiOptions _options = options.Value;

    public async Task<InventoryDataset> GetAllRecordsAsync(CancellationToken cancellationToken)
    {
        var state = new CollectionState();

        var first = await FetchAndMergePageAsync(1, state, cancellationToken).ConfigureAwait(false);
        var declaredPages = first.TotalPages!.Value;
        var declaredRecords = first.TotalRecords!.Value;

        var expectedPages = (int)Math.Ceiling(declaredRecords / (double)_options.PageSize);
        if (expectedPages != declaredPages)
        {
            LogPageCountMismatch(logger, declaredPages, declaredRecords, _options.PageSize, expectedPages);
        }

        var page = 2;
        while (true)
        {
            var pastDeclaredEnd = page > declaredPages;
            if (pastDeclaredEnd && state.DistinctRecordCount >= declaredRecords)
            {
                break;
            }

            if (page > _options.MaxPages)
            {
                throw Inconsistent(
                    $"Stopped after {_options.MaxPages} pages (MaxPages) with {state.DistinctRecordCount} of {declaredRecords} records collected.");
            }

            if (pastDeclaredEnd)
            {
                LogReadingPastDeclaredEnd(logger, page, declaredPages, state.DistinctRecordCount, declaredRecords);
            }

            var result = await FetchAndMergePageAsync(page, state, cancellationToken).ConfigureAwait(false);
            if (pastDeclaredEnd && result.Records!.Count == 0)
            {
                break;
            }

            page++;
        }

        if (state.DistinctRecordCount != declaredRecords)
        {
            throw Inconsistent(
                $"Collected {state.DistinctRecordCount} distinct records across {state.PagesFetched} pages, " +
                $"but the API reported totalRecords = {declaredRecords}. Refusing to aggregate an incomplete or inflated dataset.");
        }

        var dataset = state.ToDataset(declaredRecords);
        LogCollected(logger, dataset.Records.Count, state.PagesFetched, dataset.Report.DuplicateRecordsRemoved, dataset.Report.RejectedRecords.Count);
        return dataset;
    }

    /// <summary>Fetches one page, validates it, and merges it into <paramref name="state"/> only if it passes.</summary>
    private async Task<InventoryPageDto> FetchAndMergePageAsync(int page, CollectionState state, CancellationToken cancellationToken)
    {
        var maxAttempts = _options.PageValidationRetries + 1;
        string? lastProblem = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            InventoryPageDto dto;
            try
            {
                dto = await client.GetPageAsync(page, _options.PageSize, cancellationToken).ConfigureAwait(false);
            }
            catch (InventorySourceException ex) when (ex.Failure == InventorySourceFailure.InvalidResponse && attempt < maxAttempts)
            {
                lastProblem = ex.Message;
                LogPageRetry(logger, page, attempt, ex.Message);
                continue;
            }

            state.PagesFetched++;

            var problem = Validate(page, dto, state, isLastAttempt: attempt == maxAttempts, out var acceptWithWarning);
            if (problem is null)
            {
                if (acceptWithWarning is not null)
                {
                    LogAcceptedWithWarning(logger, page, acceptWithWarning);
                }

                state.Merge(dto.Records!);
                return dto;
            }

            lastProblem = problem;
            if (attempt < maxAttempts)
            {
                LogPageRetry(logger, page, attempt, problem);
            }
        }

        throw Inconsistent($"Page {page} failed validation after {maxAttempts} attempt(s): {lastProblem}");
    }

    private string? Validate(int page, InventoryPageDto dto, CollectionState state, bool isLastAttempt, out string? acceptWithWarning)
    {
        acceptWithWarning = null;

        if (dto.Records is null) return "response has no 'records' array";
        if (dto.Page is null || dto.PageSize is null || dto.TotalPages is null || dto.TotalRecords is null)
            return "response is missing paging metadata (page, pageSize, totalPages or totalRecords)";
        if (dto.Page != page) return $"asked for page {page} but response says page {dto.Page}";
        if (dto.PageSize != _options.PageSize) return $"asked for pageSize {_options.PageSize} but response says {dto.PageSize}";
        if (dto.TotalPages < 0 || dto.TotalRecords < 0) return "negative totalPages or totalRecords";

        if (state.Totals is { } totals && (totals.Pages != dto.TotalPages || totals.Records != dto.TotalRecords))
        {
            return $"totals changed between pages (was {totals.Pages} pages / {totals.Records} records, " +
                   $"now {dto.TotalPages} / {dto.TotalRecords}); the dataset is supposed to be static";
        }

        if (dto.Records.Any(r => r is null)) return "response contains a null record";

        var conflict = state.FindConflict(dto.Records);
        if (conflict is not null) return conflict;

        // A short page in the middle of the dataset suggests a truncated response. Ask again, but if the
        // API keeps saying the same thing, accept it: the final count check is the authority on completeness.
        if (page < dto.TotalPages && dto.Records.Count < _options.PageSize)
        {
            var message = $"page {page} of {dto.TotalPages} has only {dto.Records.Count} records (pageSize {_options.PageSize})";
            if (!isLastAttempt) return message;
            acceptWithWarning = message;
        }

        state.Totals ??= (dto.TotalPages.Value, dto.TotalRecords.Value);
        return null;
    }

    private static InventorySourceException Inconsistent(string message) =>
        new(InventorySourceFailure.InconsistentData, message);

    private sealed class CollectionState
    {
        private readonly Dictionary<int, InventoryRecordDto> _byId = new();
        private readonly List<InventoryRecordDto> _withoutId = new();
        private int _duplicates;

        public int PagesFetched { get; set; }
        public (int Pages, int Records)? Totals { get; set; }
        public int DistinctRecordCount => _byId.Count + _withoutId.Count;

        public string? FindConflict(IReadOnlyList<InventoryRecordDto> records)
        {
            var seenInPage = new Dictionary<int, InventoryRecordDto>();
            foreach (var record in records)
            {
                if (record.Id is not { } id) continue;

                if ((_byId.TryGetValue(id, out var existing) || seenInPage.TryGetValue(id, out existing)) && existing != record)
                {
                    return $"record id {id} appears more than once with different content";
                }

                seenInPage[id] = record;
            }

            return null;
        }

        public void Merge(IReadOnlyList<InventoryRecordDto> records)
        {
            foreach (var record in records)
            {
                if (record.Id is not { } id)
                {
                    _withoutId.Add(record);
                }
                else if (!_byId.TryAdd(id, record))
                {
                    _duplicates++; // FindConflict already proved the content is identical.
                }
            }
        }

        public InventoryDataset ToDataset(int reportedTotal)
        {
            var valid = new List<InventoryRecord>(_byId.Count);
            var rejected = new List<RejectedRecord>();

            foreach (var dto in _byId.Values.OrderBy(r => r.Id).Concat(_withoutId))
            {
                if (InventoryRecordValidator.TryConvert(dto, out var record, out var reason))
                {
                    valid.Add(record!);
                }
                else
                {
                    rejected.Add(new RejectedRecord(dto.Id, reason!));
                }
            }

            return new InventoryDataset(valid, new IngestionReport(reportedTotal, PagesFetched, _duplicates, rejected));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory API reports {TotalPages} pages for {TotalRecords} records at pageSize {PageSize}; expected {ExpectedPages}. Paging will rely on the record count.")]
    private static partial void LogPageCountMismatch(ILogger logger, int totalPages, int totalRecords, int pageSize, int expectedPages);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading page {Page} beyond declared totalPages {TotalPages}: only {Collected} of {TotalRecords} records collected so far.")]
    private static partial void LogReadingPastDeclaredEnd(ILogger logger, int page, int totalPages, int collected, int totalRecords);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Page {Page} attempt {Attempt} rejected, retrying: {Problem}")]
    private static partial void LogPageRetry(ILogger logger, int page, int attempt, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Page {Page} accepted despite: {Problem}")]
    private static partial void LogAcceptedWithWarning(ILogger logger, int page, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "Collected {Valid} valid records from {Pages} pages ({Duplicates} duplicates removed, {Rejected} rejected).")]
    private static partial void LogCollected(ILogger logger, int valid, int pages, int duplicates, int rejected);
}
