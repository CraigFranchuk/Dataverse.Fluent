using System.Net;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace Dataverse.Fluent;

/// <summary>
/// Builds the Dataverse resilience pipeline. The same definition is used by DI registrations
/// (<see cref="ServiceCollectionExtensions"/>) and by the <see cref="DataverseClient"/> constructors that
/// create their own <see cref="HttpClient"/>.
/// </summary>
/// <remarks>
/// Strategy order, outermost first: total timeout → retry → circuit breaker → per-attempt timeout.
/// <para>
/// A retry is counted in <c>dataverse.client.retries</c> and logged as a warning with the wait before the next
/// attempt (#339). Without that, a request Dataverse throttled looks like one slow request: the transport times the
/// whole send, the waits included.
/// </para>
/// </remarks>
internal static class DataverseResiliencePipeline
{
    internal const string PipelineName = "dataverse";

    internal static void Configure(ResiliencePipelineBuilder<HttpResponseMessage> builder, DataverseResilienceOptions options, ILogger? logger = null)
    {
        if (!options.Enabled)
            return;

        builder.AddTimeout(new HttpTimeoutStrategyOptions
        {
            Name = "TotalRequestTimeout",
            Timeout = options.TotalRequestTimeout
        });

        if (options.MaxRetryAttempts > 0)
        {
            builder.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = options.MaxRetryAttempts,
                Delay = options.MedianFirstRetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                // Service-protection responses carry Retry-After; the server-specified delay wins.
                ShouldRetryAfterHeader = true,
                ShouldHandle = args => ValueTask.FromResult(ShouldRetry(args.Outcome, args.Context.GetRequestMessage())),
                OnRetry = args =>
                {
                    ReportRetry(logger, options.MaxRetryAttempts, args);
                    return default;
                }
            });
        }

        builder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            ShouldHandle = args => ValueTask.FromResult(IsFault(args.Outcome))
        });

        builder.AddTimeout(new HttpTimeoutStrategyOptions
        {
            Name = "AttemptTimeout",
            Timeout = options.AttemptTimeout
        });
    }

    // Counts and logs an attempt that failed and is about to be sent again. The delay is the wait before the next
    // attempt: the Retry-After of the response when it has one, otherwise the backoff.
    private static void ReportRetry(ILogger? logger, int maxRetryAttempts, OnRetryArguments<HttpResponseMessage> args)
    {
        var request = args.Context.GetRequestMessage();
        var method = request?.Method.Method ?? "unknown";
        var methodTag = new KeyValuePair<string, object?>("http.request.method", method);

        string reason;
        if (args.Outcome.Result is { } response)
        {
            var statusCode = (int)response.StatusCode;
            reason = $"HTTP {statusCode}";
            DataverseTelemetry.RetryCount.Add(1, methodTag, new KeyValuePair<string, object?>("http.response.status_code", statusCode));
        }
        else
        {
            var errorType = args.Outcome.Exception?.GetType().FullName ?? "unknown";
            reason = errorType;
            DataverseTelemetry.RetryCount.Add(1, methodTag, new KeyValuePair<string, object?>("error.type", errorType));
        }

        if (logger is null || !logger.IsEnabled(LogLevel.Warning))
            return;

        // Only the path: a query string carries $filter values, which can be personal data.
        var url = request?.RequestUri is { IsAbsoluteUri: true } uri ? uri.GetLeftPart(UriPartial.Path) : request?.RequestUri?.ToString();
        logger.LogWarning(
            "Dataverse request retried: {Method} {Url} failed with {Reason} on attempt {Attempt} of {MaxAttempts}; waiting {DelayMs} ms before the next",
            method, url, reason, args.AttemptNumber + 1, maxRetryAttempts + 1, (long)args.RetryDelay.TotalMilliseconds);
    }

    /// <summary>
    /// Decides whether an attempt may be retried without risking a duplicate write.
    /// </summary>
    internal static bool ShouldRetry(Outcome<HttpResponseMessage> outcome, HttpRequestMessage? request)
    {
        // HTTP 429 is a service-protection rejection: Dataverse did not execute the request, so it is
        // safe to retry any method (honoring Retry-After).
        if (outcome.Result?.StatusCode == HttpStatusCode.TooManyRequests)
            return true;

        if (request is not null && (IsRepeatable(request.Method) || IsReadOnlyBatch(request)))
            return HttpClientResiliencePredicates.IsTransient(outcome);

        // A write that is not a delete (or an unknown method): only retry when the request never reached the server.
        return outcome.Exception is HttpRequestException
        {
            HttpRequestError: HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError
        };
    }

    /// <summary>
    /// Failures that count towards opening the circuit. Throttling (429) is expected back-pressure, not a
    /// fault, so it never opens the circuit.
    /// </summary>
    internal static bool IsFault(Outcome<HttpResponseMessage> outcome)
        => outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests
           && HttpClientResiliencePredicates.IsTransient(outcome);

    // A $batch is a POST, but one that holds only GETs changes nothing, so it is as safe to send again as a GET.
    // A long query, or a record addressed by a key IIS rejects in a URL, is sent this way (see RequestSender).
    private static bool IsReadOnlyBatch(HttpRequestMessage request)
        => request.Content is Builders.BatchContent { IsReadOnly: true };

    // Methods that can be sent again after a failure that leaves it unknown whether Dataverse processed the request.
    // The reads change nothing. A DELETE that is sent twice deletes once: the second finds the record gone, which the
    // builders report as a success (#349; see RequestSender.DeleteRecordAsync). A disassociate sent again after it was
    // applied is accepted (checked 2026-12-06, DeleteContractTests). A raw DELETE sent again gets whatever Dataverse
    // answers the second time.
    private static bool IsRepeatable(HttpMethod method)
        => method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options || method == HttpMethod.Delete;
}
