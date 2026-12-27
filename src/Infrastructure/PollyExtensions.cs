using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Polly;
using Polly.Timeout;

namespace AzureCostCli.Infrastructure;

public static class PollyExtensions
{
    /// <summary>How long a request may wait in total between its attempts. Azure can ask for more, such as when an hourly limit is reached.</summary>
    internal static readonly TimeSpan MaxTotalWait = TimeSpan.FromMinutes(5);

    /// <summary>The time limit of one attempt, when the request does not set its own. Same as the .NET default.</summary>
    internal static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromSeconds(100);

    /// <summary>Set on a request to limit the duration of one attempt. Waiting between attempts does not count.</summary>
    internal static readonly HttpRequestOptionsKey<TimeSpan> AttemptTimeout = new("AttemptTimeout");

    private const int MaxThrottleRetries = 5;
    private const int MaxFailureRetries = 3;

    /// <summary>
    /// Adds the retry policy to the client and moves the time limit from the whole call to each attempt.
    /// </summary>
    public static IHttpClientBuilder AddRetryAfterPolicy(this IHttpClientBuilder builder,
        Func<TimeSpan, Task>? delay = null) =>
        builder
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
            // The policy keeps track of the time waited, so every request needs its own.
            .AddPolicyHandler(request => GetRetryAfterPolicy(
                request.Options.TryGetValue(AttemptTimeout, out var timeout) ? timeout : DefaultAttemptTimeout, delay))
            .AddHttpMessageHandler(() => new BufferResponseHandler());

    /// <summary>
    /// Waits and retries when Azure limits the number of requests (429), and briefly after a server or network error.
    /// Use a policy for one request only.
    /// </summary>
    public static IAsyncPolicy<HttpResponseMessage> GetRetryAfterPolicy(TimeSpan? attemptTimeout = null,
        Func<TimeSpan, Task>? delay = null)
    {
        delay ??= Task.Delay;
        var waited = TimeSpan.Zero;
        var nextWait = TimeSpan.Zero;
        var throttled = false;
        var throttleRetries = 0;
        var failureRetries = 0;

        bool ShouldRetryResponse(HttpResponseMessage response)
        {
            throttled = response.StatusCode == HttpStatusCode.TooManyRequests;
            if (throttled)
            {
                return throttleRetries < MaxThrottleRetries &&
                       FitsInTotalWait(GetRetryAfter(response) ?? Backoff(5, throttleRetries));
            }

            return IsTemporaryServerError(response.StatusCode) &&
                   failureRetries < MaxFailureRetries &&
                   FitsInTotalWait(GetRetryAfter(response) ?? Backoff(1, failureRetries));
        }

        bool ShouldRetryException(HttpRequestException exception)
        {
            throttled = false;
            return IsTemporaryNetworkError(exception) &&
                   failureRetries < MaxFailureRetries &&
                   FitsInTotalWait(Backoff(1, failureRetries));
        }

        bool FitsInTotalWait(TimeSpan wait)
        {
            nextWait = wait;
            return waited + wait <= MaxTotalWait;
        }

        var retry = Policy<HttpResponseMessage>
            .Handle<HttpRequestException>(ShouldRetryException)
            .OrResult(ShouldRetryResponse)
            .WaitAndRetryAsync(
                retryCount: MaxThrottleRetries + MaxFailureRetries,
                // The wait is in onRetryAsync, so it can show a message and tests can replace it.
                sleepDurationProvider: _ => TimeSpan.Zero,
                onRetryAsync: async (_, _) =>
                {
                    if (throttled) throttleRetries++;
                    else failureRetries++;

                    waited += nextWait;
                    var seconds = Math.Ceiling(nextWait.TotalSeconds);
                    var unit = seconds == 1 ? "second" : "seconds";
                    var reason = throttled
                        ? "Azure limits the number of requests."
                        : "Azure did not respond correctly.";
                    await WaitNotifier.ShowWhile($"{reason} Trying again in {seconds} {unit}...", () => delay(nextWait));
                });

        return retry.WrapAsync(Policy.TimeoutAsync<HttpResponseMessage>(attemptTimeout ?? DefaultAttemptTimeout));
    }

    /// <summary>
    /// Returns the longest wait that the response asks for. Cost Management can send a retry-after header for each
    /// of its limits (such as query units, entity, tenant and client type), and all of them must have passed.
    /// </summary>
    internal static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var waits = response.Headers
            .Where(header => header.Key.Contains("retry-after", StringComparison.OrdinalIgnoreCase))
            .SelectMany(header => header.Value)
            .Select(ParseRetryAfter)
            .OfType<TimeSpan>()
            .ToList();

        if (waits.Count == 0) return null;

        // Never retry immediately, also not when the header says 0 or has a date in the past.
        var longest = waits.Max();
        return longest < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : longest;
    }

    private static TimeSpan? ParseRetryAfter(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return TimeSpan.FromSeconds(seconds);

        return DateTimeOffset.TryParseExact(value, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
            out var date)
            ? date - DateTimeOffset.UtcNow
            : null;
    }

    private static TimeSpan Backoff(int firstSeconds, int retries) =>
        TimeSpan.FromSeconds(firstSeconds * Math.Pow(2, retries));

    private static bool IsTemporaryServerError(HttpStatusCode statusCode) => statusCode
        is HttpStatusCode.InternalServerError
        or HttpStatusCode.BadGateway
        or HttpStatusCode.ServiceUnavailable
        or HttpStatusCode.GatewayTimeout;

    // An unknown host name or a refused certificate does not get better within a few seconds.
    private static bool IsTemporaryNetworkError(HttpRequestException exception) => exception.HttpRequestError
        is not (HttpRequestError.NameResolutionError
        or HttpRequestError.SecureConnectionError
        or HttpRequestError.ProxyTunnelError);

    /// <summary>
    /// Reads the whole response inside the policy, so its time limit and retries also cover the content.
    /// </summary>
    private class BufferResponseHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            return response;
        }
    }
}
