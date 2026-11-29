using System.Net;
using System.Text;

namespace InventoryAggregation.Tests.TestSupport;

/// <summary>Primary HTTP handler that plays back a script of responses (or failures) in order.</summary>
internal sealed class ScriptedHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _script = new();
    private readonly object _lock = new();

    public List<HttpRequestMessage> Requests { get; } = [];
    public List<DateTimeOffset> RequestTimes { get; } = [];

    public ScriptedHttpHandler Respond(HttpStatusCode status, string body = "", Action<HttpResponseMessage>? configure = null) =>
        Then((_, _) =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            configure?.Invoke(response);
            return Task.FromResult(response);
        });

    public ScriptedHttpHandler Throw(Exception exception) => Then((_, _) => Task.FromException<HttpResponseMessage>(exception));

    public ScriptedHttpHandler Hang() => Then(async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("unreachable");
    });

    public ScriptedHttpHandler Then(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> step)
    {
        _script.Enqueue(step);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> step;
        lock (_lock)
        {
            Requests.Add(request);
            RequestTimes.Add(DateTimeOffset.UtcNow);
            if (!_script.TryDequeue(out step!))
            {
                throw new InvalidOperationException($"No scripted response left for request #{Requests.Count}.");
            }
        }

        return step(request, cancellationToken);
    }

    public static string PageJson(int page = 1, int totalPages = 1, int totalRecords = 1, int pageSize = 25) =>
        $$"""
        {"records":[{"id":1001,"name":"Thermal Receipt Printer","category":"Electronics","price":149.99,"quantity":12,"lastUpdated":"2026-10-15T12:30:00Z"}],
         "page":{{page}},"pageSize":{{pageSize}},"totalPages":{{totalPages}},"totalRecords":{{totalRecords}}}
        """;
}
