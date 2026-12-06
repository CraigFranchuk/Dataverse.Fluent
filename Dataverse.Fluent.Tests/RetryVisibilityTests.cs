using System.Diagnostics.Metrics;
using System.Net;
using Dataverse.Fluent.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.Tests;

/// <summary>
/// A retry is counted in <c>dataverse.client.retries</c> and logged with the wait before the next attempt (#339), on
/// the pipeline the client builds for itself and on the one <c>AddDataverseClient</c> builds.
/// </summary>
public class RetryVisibilityTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private const string RetryMessage = "Dataverse request retried";

    private static DataverseResilienceOptions FastOptions() => new()
    {
        MaxRetryAttempts = 3,
        MedianFirstRetryDelay = TimeSpan.Zero,
        AttemptTimeout = TimeSpan.FromSeconds(10),
        TotalRequestTimeout = TimeSpan.FromSeconds(30)
    };

    private static DataverseClient OwnedClient(StubHandler primary, ILogger logger)
        => new(new DataverseClientOptions { BaseUrl = BaseUrl, TokenProvider = () => Task.FromResult("t"), Resilience = FastOptions() },
            httpClient: null, primaryHandler: primary, logger: logger);

    private static DataverseClient InjectedClient(StubHandler primary, ILogger<DataverseClient> logger)
    {
        var services = new ServiceCollection();
        services.AddSingleton(logger);
        services.AddDataverseClient(BaseUrl, () => Task.FromResult("t"), configureResilience: o =>
            {
                var fast = FastOptions();
                o.MaxRetryAttempts = fast.MaxRetryAttempts;
                o.MedianFirstRetryDelay = fast.MedianFirstRetryDelay;
                o.AttemptTimeout = fast.AttemptTimeout;
                o.TotalRequestTimeout = fast.TotalRequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => primary);
        return services.BuildServiceProvider().GetRequiredService<DataverseClient>();
    }

    private static List<string> Retries(TestLogger<DataverseClient> logger)
        => [.. logger.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.StartsWith(RetryMessage, StringComparison.Ordinal)).Select(e => e.Message)];

    // The meter is shared by every test in the process, so each test here fails with a status code of its own and
    // counts only the retries tagged with it.
    private sealed class RetryCounter : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<Dictionary<string, object?>> _retries = [];

        public RetryCounter()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == DataverseTelemetry.MeterName && instrument.Name == "dataverse.client.retries")
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
            {
                var retry = new Dictionary<string, object?>();
                foreach (var tag in tags)
                    retry[tag.Key] = tag.Value;

                lock (_retries)
                {
                    for (var i = 0; i < measurement; i++)
                        _retries.Add(retry);
                }
            });
            _listener.Start();
        }

        public List<Dictionary<string, object?>> WithStatus(HttpStatusCode status)
        {
            lock (_retries)
                return [.. _retries.Where(r => r.TryGetValue("http.response.status_code", out var code) && Equals(code, (int)status))];
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public async Task OwnedPipeline_ARetry_IsCountedAndLogged()
    {
        const HttpStatusCode Status = HttpStatusCode.InsufficientStorage;
        using var counter = new RetryCounter();
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, n) => n == 1 ? new HttpResponseMessage(Status) : StubHandler.Json());
        using var client = OwnedClient(primary, logger);

        await client.Query<TestAccount>().Top(5).GetListAsync(TestContext.Current.CancellationToken);

        var retry = Assert.Single(counter.WithStatus(Status));
        Assert.Equal("GET", retry["http.request.method"]);

        var message = Assert.Single(Retries(logger));
        Assert.Contains("GET", message);
        Assert.Contains("HTTP 507", message);
        Assert.Contains("attempt 1 of 4", message);
    }

    [Fact]
    public async Task InjectedPipeline_ARetry_IsCountedAndLogged()
    {
        const HttpStatusCode Status = HttpStatusCode.LoopDetected;
        using var counter = new RetryCounter();
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, n) => n == 1 ? new HttpResponseMessage(Status) : StubHandler.Json());
        var client = InjectedClient(primary, logger);

        await client.Query<TestAccount>().Top(5).GetListAsync(TestContext.Current.CancellationToken);

        var retry = Assert.Single(counter.WithStatus(Status));
        Assert.Equal("GET", retry["http.request.method"]);

        var message = Assert.Single(Retries(logger));
        Assert.Contains("HTTP 508", message);
        Assert.Contains("attempt 1 of 4", message);
    }

    [Fact]
    public async Task EachFailedAttempt_IsOneRetry()
    {
        const HttpStatusCode Status = HttpStatusCode.NotExtended;
        using var counter = new RetryCounter();
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, n) => n <= 2 ? new HttpResponseMessage(Status) : StubHandler.Json());
        using var client = OwnedClient(primary, logger);

        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, counter.WithStatus(Status).Count);
        var messages = Retries(logger);
        Assert.Equal(2, messages.Count);
        Assert.Contains("attempt 1 of 4", messages[0]);
        Assert.Contains("attempt 2 of 4", messages[1]);
    }

    [Fact]
    public async Task AThrottledRequest_LogsTheRetryAfterWait()
    {
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, n) =>
        {
            if (n > 1)
                return StubHandler.Json();

            var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return throttled;
        });
        using var client = OwnedClient(primary, logger);

        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        // The backoff of these options is zero, so the second is the server's.
        var message = Assert.Single(Retries(logger));
        Assert.Contains("HTTP 429", message);
        Assert.Contains("waiting 1000 ms", message);
    }

    [Fact]
    public async Task TheLoggedUrl_HasNoQueryString()
    {
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, n) => n == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : StubHandler.Json());
        using var client = OwnedClient(primary, logger);

        await client.Query<TestAccount>().Where(a => a.Name == "Contoso").GetListAsync(TestContext.Current.CancellationToken);

        var message = Assert.Single(Retries(logger));
        Assert.DoesNotContain("Contoso", message);
        Assert.DoesNotContain("$filter", message);
    }

    [Fact]
    public async Task ARetryAfterAnException_NamesTheException()
    {
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, n) => n == 1
            ? throw new HttpRequestException(HttpRequestError.ConnectionError, "connection refused")
            : StubHandler.Json());
        using var client = OwnedClient(primary, logger);

        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Contains("System.Net.Http.HttpRequestException", Assert.Single(Retries(logger)));
    }

    [Fact]
    public async Task ARequestThatSucceedsFirstTime_LogsNoRetry()
    {
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, _) => StubHandler.Json());
        using var client = OwnedClient(primary, logger);

        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(Retries(logger));
    }

    [Fact]
    public async Task AFailureThatIsNotRetried_LogsNoRetry()
    {
        // A write that reached Dataverse is not sent again, so there is no retry to report.
        var logger = new TestLogger<DataverseClient>();
        var primary = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = OwnedClient(primary, logger);

        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>().Set("name", "x").CreateAsync(TestContext.Current.CancellationToken));

        Assert.Empty(Retries(logger));
    }
}
