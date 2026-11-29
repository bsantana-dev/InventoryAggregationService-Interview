# Inventory Aggregation Service

A small ASP.NET Core (.NET 10) service that reads every record from the paginated Inventory API,
checks that what it collected is complete and consistent, aggregates the available stock by
category, and serves the result from one GET endpoint.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.100 or later; see `global.json`)
- An Inventory API key

## Configure the API key

The key is never stored in the repository. `appsettings.json` contains the base URL and an empty
`ApiKey`; supply the key in one of these ways.

**User secrets (recommended for local development):**

```bash
cd src/InventoryAggregation.Api
dotnet user-secrets set "InventoryApi:ApiKey" "<your-api-key>"
```

**Environment variable (CI, containers, a one-off run):**

```bash
export InventoryApi__ApiKey="<your-api-key>"         # bash/zsh
$env:InventoryApi__ApiKey = "<your-api-key>"          # PowerShell
```

The base URL defaults to `https://stg.prologmobile.com/` and can be overridden the same way
(`InventoryApi:BaseUrl` / `InventoryApi__BaseUrl`). The app refuses to start if the key or URL is
missing, with a message saying which setting is wrong.

## Run

```bash
dotnet run --project src/InventoryAggregation.Api --launch-profile http
```

Then call:

```bash
curl http://localhost:5131/api/inventory/categories
```

| Endpoint | Purpose |
|---|---|
| `GET /api/inventory/categories` | Aggregated inventory by category |
| `GET /health` | Liveness check (does not call the upstream API) |

The first call takes about 11 seconds: the upstream API allows 5 requests per 10 seconds and the
dataset is 7 pages, so the client waits for the rate limiter rather than collecting 429s. The result
is then cached for 5 minutes (`Inventory:CacheDuration`), so later calls return immediately.

## Run the tests

```bash
dotnet test
```

The tests do not need the network or an API key. They cover the aggregation rules, the paging and
completeness checks, the HTTP client's resilience pipeline (retries, timeouts, Retry-After, rate
limiting, error mapping), and the endpoint end to end against a fake upstream.

## Response

```json
{
  "categories": [
    {
      "category": "Electronics",
      "totalInventoryValue": 18253.18,
      "availableRecordCount": 25,
      "mostRecentlyUpdated": { "id": 1037, "name": "Barcode Scanner MK-1037", "lastUpdated": "2026-09-23T17:05:00Z" },
      "items": [
        { "id": 1002, "name": "...", "price": 8.24, "quantity": 8, "lastUpdated": "2026-09-09T22:31:00Z" }
      ]
    }
  ],
  "metadata": {
    "generatedAt": "2026-11-25T18:37:52.4185293Z",
    "sourceRecordCount": 157,
    "availableRecordCount": 136,
    "excludedZeroQuantityCount": 21,
    "duplicateRecordsRemoved": 3,
    "pagesFetched": 7,
    "rejectedRecords": []
  }
}
```

This follows the suggested shape, with one addition: `metadata`. It says how many records were
read, how many were left out and why (zero quantity, duplicates, failed validation), and when the
result was computed. A consumer can then check the figures against the source without guessing.

When the upstream API cannot produce a trustworthy dataset, the endpoint returns an
[RFC 9457 problem](https://www.rfc-editor.org/rfc/rfc9457) response instead of partial figures:

| Status | When | `failure` |
|---|---|---|
| 503 Service Unavailable | Upstream unreachable, or still returning 5xx/429 after retries | `Unavailable` |
| 504 Gateway Timeout | Upstream did not answer within the time budget | `Timeout` |
| 502 Bad Gateway | Upstream rejected our key (401/403) | `Unauthorized` |
| 502 Bad Gateway | Upstream rejected the request (other 4xx) | `RequestRejected` |
| 502 Bad Gateway | Body could not be parsed | `InvalidResponse` |
| 502 Bad Gateway | Pages do not add up to a complete, consistent dataset | `InconsistentData` |
| 500 Internal Server Error | Anything unexpected; details are logged, not returned | n/a |

## What the staging API actually does

I probed the API before writing the client. These behaviours shaped the design:

- **Rate limiting.** More than 5 requests in 10 seconds returns `429` with
  `"Rate limit of 5 requests per 10 seconds exceeded."` and no `Retry-After` header.
- **Overlapping pages.** Even-numbered pages start by repeating the last record of the previous
  page, so they carry `pageSize + 1` records (at `pageSize=25`, ids 1025, 1075 and 1125 appear twice).
  Naively concatenating pages gives 160 records instead of 157 and inflates the totals.
- **Inconsistent category spelling.** `"Electronics"`, `"  electronics "`, `"ELECTRONICS"` and so on
  are all the same category.
- **A "Discontinued" category** in which every record has quantity 0.
- Pages past the end return `200` with an empty `records` array. Invalid `page`/`pageSize` returns
  `400`, and a missing or wrong key returns `401` (header `X-Api-Key`). I did not see a `500` while
  testing, but the client treats it like any other transient failure.

## Architecture

```
src/
  InventoryAggregation.Core            domain model, aggregation rules, summary service, cache decorator
  InventoryAggregation.Infrastructure  Inventory API client, resilience pipeline, paging + completeness checks
  InventoryAggregation.Api             minimal API endpoint, error mapping, composition root (DI)
tests/
  InventoryAggregation.Tests           unit tests per layer, plus end-to-end tests with a fake upstream
```

The split follows the two things most likely to change for different reasons: **what the business
wants computed** and **how we get data out of this particular API**.

- **Core** has no reference to HTTP, JSON or ASP.NET. `InventoryAggregator` is a pure function from
  records to category summaries, with an injected `ICategoryNormalizer`. `IInventoryRecordSource` is
  the only way Core asks for data, and its contract is *the complete dataset or an
  `InventorySourceException`*: never a partial list. `CachedInventorySummaryService` is a decorator, so
  caching can be removed or replaced without touching the aggregation.
- **Infrastructure** has two layers on purpose:
  - `InventoryApiClient` (typed `HttpClient` from `IHttpClientFactory`) performs one page request and
    turns every outcome into either a DTO or an `InventorySourceException` with a failure kind. Retries,
    timeouts and rate limiting come from a `Microsoft.Extensions.Http.Resilience` pipeline registered
    on the client (see below).
  - `InventoryApiRecordSource` owns paging and treats each `200` as a claim to be checked: page and
    page size echoed back, totals stable across pages, duplicate ids identical, no short pages in the
    middle, and finally *distinct records == totalRecords*. A page that fails a check is re-requested
    (`PageValidationRetries`, default 2). If it still fails, the whole request fails with
    `InconsistentData`. This class depends only on `IInventoryApiClient`, so its rules are tested
    without HTTP.
  - `InventoryRecordValidator` maps untrusted wire records to domain records. Every DTO field is
    nullable so a missing value becomes a named rejection reason rather than a silent `0`.
- **Api** is thin: it maps the domain summary to response contracts and failure kinds to status codes.
  `ServiceCollectionExtensions` is the composition root.

### The resilience pipeline

Registered with `AddResilienceHandler` (Polly v8 underneath). From outermost to innermost:

1. **Total timeout** (60 s): caps one logical request, including all retries and waits.
2. **Retry** (5 retries, exponential backoff from 1 s with jitter): retries `408`, `429`, `5xx`,
   `HttpRequestException` and per-attempt timeouts, and waits for `Retry-After` when the server sends
   one. Other `4xx` responses are not retried, because sending the same bad request again will not help.
3. **Rate limiter** (sliding window, 5 permits per 11 s, shared singleton): every attempt, retries
   included, waits for a permit, so we stay under the upstream limit instead of bouncing off it. The
   limiter is a DI singleton so it survives `IHttpClientFactory` handler rotation.
4. **Attempt timeout** (10 s): caps a single HTTP attempt.

All values are under `InventoryApi:Resilience` in configuration.

## Decisions and assumptions

- **Category names are case- and whitespace-insensitive.** Trimmed, internal whitespace collapsed,
  and title-cased with the invariant culture (`"  home & kitchen "` becomes `"Home & Kitchen"`). The
  items under a category show the normalised name, not the raw upstream spelling.
- **Categories with no available records are left out** (here, "Discontinued"). Rule 1 says
  zero-quantity records contribute to no figure, and a category with no figures has nothing to report.
  The zero-quantity count is in `metadata.excludedZeroQuantityCount`.
- **Duplicates:** the same id with identical content is counted once. The same id with *different*
  content is treated as an error (`InconsistentData`), since choosing one copy would be a guess.
- **Completeness is all or nothing.** If the distinct record count does not equal `totalRecords`, or
  the totals change between pages, the endpoint returns 502 rather than figures computed from part of
  the data. If the count is short after the declared last page, the client keeps reading until it gets
  an empty page (up to `MaxPages`), in case `totalPages` was under-reported.
- **Invalid records** (missing fields, blank name or category, negative price or quantity, unparseable
  timestamp) are excluded from every figure and listed in `metadata.rejectedRecords` with the reason.
  They still count towards the completeness check, because the API did send them. Failing the whole
  request for one bad record felt too strict, and silently dropping it felt too quiet.
- **Most recently updated ties** are broken by the highest id, so the answer is deterministic.
  Timestamps are compared as instants (offsets are honoured and output is UTC). A timestamp without
  an offset is assumed to be UTC, as the API documents.
- **Money is `decimal` end to end**, including JSON deserialisation, so totals have no floating-point
  error. Totals are not rounded: with two-decimal prices and whole quantities they are exact.
- **Ordering:** categories alphabetically, items by id.
- **Caching:** the dataset is documented as static, and one summary costs about 11 seconds of
  rate-limited upstream calls. The last successful summary is cached for 5 minutes, concurrent misses
  share one upstream fetch, and failures are never cached.
- **Page size 25** (the maximum) to make as few rate-limited requests as possible.

## Known limitations and what I would do next

- **Cold-start latency.** The first request after startup or cache expiry takes about 11 seconds.
  With more time I would warm the cache in a hosted service at startup and refresh it in the
  background (serve stale while revalidating), so callers never wait on the upstream API.
- **Single instance only.** The cache and the rate limiter are in-process. Several instances would
  each have their own budget and together exceed the upstream limit. A distributed cache and a shared
  limiter (for example Redis) would fix that.
- **One bad field fails a whole page.** A wrong JSON *type* (for example `"quantity": "12"`) makes
  `System.Text.Json` reject the entire page; after the page retries that becomes `InvalidResponse`.
  Parsing records individually from `JsonElement` would let us reject just that record.
- **No circuit breaker.** For a single, cached endpoint retries plus timeouts were enough. With
  steady traffic against a flaky upstream, a circuit breaker would stop us from piling on.
- **Rate-limit window is tuned by observation.** At exactly 10 s I still saw occasional 429s, at 11 s
  none. The retry policy covers any that slip through, but the real limit should be confirmed with the
  API owners.
- **The duplicate-at-page-boundary behaviour** looks like an off-by-one bug upstream. The client handles
  it generically (dedupe identical records, then check the count) rather than special-casing "skip the
  first record of even pages", so a fix upstream will not break us.
- No authentication, OpenAPI document or container image for this service itself; all would be
  straightforward to add.
