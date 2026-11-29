using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InventoryAggregation.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Polly.RateLimiting;
using Polly.Timeout;

namespace InventoryAggregation.Infrastructure.InventoryApi;

/// <summary>
/// Typed HttpClient (created by IHttpClientFactory). Retries, timeouts and rate limiting are
/// applied by the resilience handler registered in <see cref="InventoryApiServiceCollectionExtensions"/>;
/// by the time a response or exception reaches this class, those policies are exhausted, so
/// here we only translate the outcome into a domain failure.
/// </summary>
public sealed partial class InventoryApiClient(HttpClient httpClient, ILogger<InventoryApiClient> logger) : IInventoryApiClient
{
    public async Task<InventoryPageDto> GetPageAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var path = $"api/records?page={page}&pageSize={pageSize}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // The caller gave up; that is not an upstream failure.
        }
        catch (TimeoutRejectedException ex)
        {
            throw Fail(InventorySourceFailure.Timeout, $"Inventory API did not respond in time for page {page}.", ex);
        }
        catch (OperationCanceledException ex)
        {
            // HttpClient.Timeout (or another inner timeout) surfaces as a cancellation we did not ask for.
            throw Fail(InventorySourceFailure.Timeout, $"Inventory API request for page {page} timed out.", ex);
        }
        catch (RateLimiterRejectedException ex)
        {
            throw Fail(InventorySourceFailure.Unavailable, "Client-side rate limiter queue is full; too many concurrent requests to the Inventory API.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw Fail(InventorySourceFailure.Unavailable, $"Could not reach the Inventory API for page {page}: {ex.Message}", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw FailForStatus(response.StatusCode, page);
            }

            try
            {
                var dto = await response.Content.ReadFromJsonAsync<InventoryPageDto>(cancellationToken)
                    .ConfigureAwait(false);
                return dto ?? throw Fail(InventorySourceFailure.InvalidResponse, $"Inventory API returned an empty body for page {page}.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (JsonException ex)
            {
                throw Fail(InventorySourceFailure.InvalidResponse, $"Inventory API returned malformed JSON for page {page}: {ex.Message}", ex);
            }
            catch (NotSupportedException ex)
            {
                throw Fail(InventorySourceFailure.InvalidResponse, $"Inventory API returned unsupported content type '{response.Content.Headers.ContentType}' for page {page}.", ex);
            }
            catch (HttpRequestException ex)
            {
                // Connection dropped while reading the body.
                throw Fail(InventorySourceFailure.Unavailable, $"Connection to the Inventory API failed while reading page {page}: {ex.Message}", ex);
            }
            catch (IOException ex)
            {
                throw Fail(InventorySourceFailure.Unavailable, $"Connection to the Inventory API failed while reading page {page}: {ex.Message}", ex);
            }
        }
    }

    private InventorySourceException FailForStatus(HttpStatusCode status, int page)
    {
        var code = (int)status;
        var failure = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => InventorySourceFailure.Unauthorized,
            HttpStatusCode.RequestTimeout => InventorySourceFailure.Timeout,
            HttpStatusCode.TooManyRequests => InventorySourceFailure.Unavailable,
            _ when code >= 500 => InventorySourceFailure.Unavailable,
            _ when code >= 400 => InventorySourceFailure.RequestRejected,
            // 1xx/3xx that HttpClient did not follow: we cannot use it.
            _ => InventorySourceFailure.InvalidResponse,
        };

        return Fail(failure, $"Inventory API returned HTTP {code} ({status}) for page {page}.");
    }

    private InventorySourceException Fail(InventorySourceFailure failure, string message, Exception? inner = null)
    {
        LogFailure(logger, failure, message, inner);
        return new InventorySourceException(failure, message, inner);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory API call failed ({Failure}): {Detail}")]
    private static partial void LogFailure(ILogger logger, InventorySourceFailure failure, string detail, Exception? exception);
}
