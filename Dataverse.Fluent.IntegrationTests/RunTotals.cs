using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.IntegrationTests;

/// <summary>
/// Adds up what a run of the integration tests spent on requests, and how often Dataverse made the client retry, so
/// that two runs can be compared and a throttled run can be told from a slow client (#339).
/// </summary>
/// <remarks>
/// The request and retry counts come from the <c>Dataverse.Fluent</c> meter, so they cover every client in the
/// process, the ones a test builds for itself included. The time spent waiting before retries comes from the retry
/// warnings of the fixture's own client, which this logs for: a retry of another client is counted, and its wait is not.
/// </remarks>
internal sealed class RunTotals : ILogger<DataverseHttpTransport>, IDisposable
{
    private const string RetryMessage = "Dataverse request retried";

    private readonly MeterListener _listener = new();
    private long _requests;
    private long _retries;
    private double _requestMilliseconds;
    private long _retryWaitMilliseconds;

    public RunTotals()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == DataverseTelemetry.MeterName)
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
        {
            if (instrument.Name == "dataverse.client.requests")
                Interlocked.Add(ref _requests, measurement);
            else if (instrument.Name == "dataverse.client.retries")
                Interlocked.Add(ref _retries, measurement);
        });
        _listener.SetMeasurementEventCallback<double>((instrument, measurement, _, _) =>
        {
            if (instrument.Name != "dataverse.client.duration")
                return;

            // A double has no Interlocked.Add.
            double before, after;
            do
            {
                before = Volatile.Read(ref _requestMilliseconds);
                after = before + measurement;
            }
            while (Interlocked.CompareExchange(ref _requestMilliseconds, after, before) != before);
        });
        _listener.Start();
    }

    /// <summary>Writes the totals to the test output.</summary>
    public void Print()
    {
        var requests = Interlocked.Read(ref _requests);
        var retries = Interlocked.Read(ref _retries);
        var seconds = Volatile.Read(ref _requestMilliseconds) / 1000;
        var waited = Interlocked.Read(ref _retryWaitMilliseconds) / 1000.0;

        // A request's time includes its retries and the waits before them.
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Integration test requests: {requests} requests took {seconds:F1} s in total; {retries} retries, " +
            $"with {waited:F1} s of that spent waiting before a retry of the shared client."));
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel != LogLevel.Warning || state is not IReadOnlyList<KeyValuePair<string, object?>> values)
            return;

        var isRetry = false;
        long delay = 0;
        foreach (var (key, value) in values)
        {
            if (key == "{OriginalFormat}")
                isRetry = value is string format && format.StartsWith(RetryMessage, StringComparison.Ordinal);
            else if (key == "DelayMs" && value is long milliseconds)
                delay = milliseconds;
        }

        if (!isRetry)
            return;

        Interlocked.Add(ref _retryWaitMilliseconds, delay);
        Console.WriteLine(formatter(state, exception));
    }

    public void Dispose() => _listener.Dispose();
}
