using System.Net;
using AzureCostCli.Commands;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using AzureCostCli.OutputFormatters.SpectreConsole;
using AzureCostCli.Tests.CostApi;
using AzureCostCli.Tests.OutputFormatters;
using Polly.Timeout;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Infrastructure;

[Collection("ConsoleOutputTests")]
public class PollyExtensionsTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task OtherResponses_AreNotRetried(HttpStatusCode statusCode)
    {
        var azure = new FakeAzure((_, _) => new HttpResponseMessage(statusCode));

        (await Get(azure)).StatusCode.ShouldBe(statusCode);

        azure.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Throttled_WaitsForTheLongestLimit()
    {
        var azure = new FakeAzure(FailFirst(1, () => Throttled(
            ("x-ms-ratelimit-microsoft.costmanagement-qpu-retry-after", "4"),
            ("x-ms-ratelimit-microsoft.costmanagement-entity-retry-after", "31"),
            ("x-ms-ratelimit-microsoft.costmanagement-tenant-retry-after", "9"),
            ("x-ms-ratelimit-microsoft.costmanagement-clienttype-retry-after", "invalid"))));

        (await Get(azure)).StatusCode.ShouldBe(HttpStatusCode.OK);

        azure.Waits.ShouldBe([TimeSpan.FromSeconds(31)]);
    }

    [Fact]
    public async Task Throttled_WithoutHeader_WaitsLongerEachTime()
    {
        var azure = new FakeAzure((_, _) => Throttled());

        (await Get(azure)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        azure.Waits.Select(wait => wait.TotalSeconds).ShouldBe([5, 10, 20, 40, 80]);
    }

    [Fact]
    public async Task Throttled_StopsWhenTheTotalWaitIsTooLong()
    {
        var azure = new FakeAzure((_, _) => Throttled(("Retry-After", "140")));

        (await Get(azure)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        azure.Waits.Count.ShouldBe(2); // a third wait would exceed 5 minutes
    }

    [Fact]
    public async Task Throttled_ForAnHour_FailsAtOnce()
    {
        var azure = new FakeAzure((_, _) => Throttled(("Retry-After", "3000")));

        await Get(azure);

        azure.Waits.ShouldBeEmpty();
    }

    [Fact]
    public void RetryAfter_CanBeADate_AndIsNeverZero()
    {
        var date = DateTimeOffset.UtcNow.AddSeconds(60).ToString("r");

        PollyExtensions.GetRetryAfter(Throttled(("Retry-After", date)))!.Value.TotalSeconds.ShouldBeInRange(50, 60);
        PollyExtensions.GetRetryAfter(Throttled(("Retry-After", "0"))).ShouldBe(TimeSpan.FromSeconds(1));
        PollyExtensions.GetRetryAfter(Throttled()).ShouldBeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task ServerErrors_AreRetriedAFewTimes(HttpStatusCode statusCode)
    {
        var azure = new FakeAzure((_, _) => new HttpResponseMessage(statusCode));

        (await Get(azure)).StatusCode.ShouldBe(statusCode);

        azure.Waits.Select(wait => wait.TotalSeconds).ShouldBe([1, 2, 4]);
    }

    [Fact]
    public async Task NetworkError_IsRetried()
    {
        var azure = new FakeAzure(FailFirst(2,
            () => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection reset")));

        (await Get(azure)).StatusCode.ShouldBe(HttpStatusCode.OK);

        azure.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task UnknownHost_IsNotRetried()
    {
        var azure = new FakeAzure((_, _) =>
            throw new HttpRequestException(HttpRequestError.NameResolutionError, "Unknown host"));

        await Should.ThrowAsync<HttpRequestException>(() => Get(azure));

        azure.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task HttpTimeout_LimitsOneAttempt_AndNotTheWait()
    {
        // Two real waits that together take longer than the time limit of an attempt.
        var delay = TimeSpan.FromMilliseconds(400);
        var attempts = 0;
        var policy = PollyExtensions.GetRetryAfterPolicy(TimeSpan.FromMilliseconds(500), _ => Task.Delay(delay));

        var response = await policy.ExecuteAsync(() =>
            Task.FromResult(++attempts <= 2 ? Throttled(("Retry-After", "60")) : new HttpResponseMessage(HttpStatusCode.OK)));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        new FakeAzure((_, _) => Throttled()).CreateClientFactory().CreateClient("CostApi").Timeout
            .ShouldBe(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public async Task HttpTimeout_OfTheRetriever_StopsASlowResponse()
    {
        var azure = new FakeAzure((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent() });
        var retriever = azure.CreateRetriever();
        retriever.HttpTimeout = TimeSpan.FromMilliseconds(50);

        await Should.ThrowAsync<TimeoutRejectedException>(() =>
            retriever.RetrieveBudgets(false, Scope.Subscription(FakeAzure.SubscriptionId))
                .WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Waiting_IsReportedOnStderr_UnlessQuiet(bool quiet)
    {
        var azure = new FakeAzure(FailFirst(1, () => Throttled(("Retry-After", "42"))));

        var (stdout, stderr) = await Capture(quiet, () => Get(azure));

        stdout.ShouldBeEmpty();
        stderr.Trim().ShouldBe(quiet
            ? ""
            : "Azure limits the number of requests. Trying again in 42 seconds...");
    }

    [Fact]
    public async Task Waiting_IsShownInTheStatusSpinner()
    {
        var during = "";
        var after = "";
        var stderr = "";

        await ConsoleCapture.Run(80, color: false, async () =>
        {
            (_, stderr) = await Capture(false, () => new StatusExt(Spectre.Console.AnsiConsole.Console)
                .StartAsync<object?>("Fetching...", async status =>
                {
                    var policy = PollyExtensions.GetRetryAfterPolicy(delay: _ =>
                    {
                        during = status.Status;
                        return Task.CompletedTask;
                    });
                    var respond = FailFirst(1, () => Throttled(("Retry-After", "42")));
                    await policy.ExecuteAsync(() => Task.FromResult(respond("", "")));
                    after = status.Status;
                    return null;
                }));
        });

        during.ShouldBe("Azure limits the number of requests. Trying again in 42 seconds...");
        after.ShouldBe("Fetching...");
        stderr.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.FailedDependency, false)] // no forecast for this subscription
    public async Task Forecast_MissingForATemporaryReason_IsReported(HttpStatusCode statusCode, bool reported)
    {
        var azure = new FakeAzure((_, _) => new HttpResponseMessage(statusCode));

        var (_, stderr) = await Capture(false, async () => (await azure.CreateRetriever().RetrieveForecastedCosts(false,
            Scope.Subscription(FakeAzure.SubscriptionId), [], MetricType.ActualCost, TimeframeType.Custom,
            new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31))).ShouldBeEmpty());

        stderr.Contains("there is no forecast").ShouldBe(reported);
    }

    private static async Task<HttpResponseMessage> Get(FakeAzure azure) =>
        await azure.CreateClientFactory().CreateClient("CostApi").GetAsync("example");

    private static Func<string, string, HttpResponseMessage> FailFirst(int count, Func<HttpResponseMessage> fail)
    {
        var requests = 0;
        return (_, _) => ++requests <= count ? fail() : new HttpResponseMessage(HttpStatusCode.OK);
    }

    private static HttpResponseMessage Throttled(params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        foreach (var (name, value) in headers)
            response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    internal static async Task<(string Stdout, string Stderr)> Capture(bool quiet, Func<Task> run)
    {
        var (originalOut, originalError) = (Console.Out, Console.Error);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            WaitNotifier.Quiet = quiet;
            await run();
        }
        finally
        {
            WaitNotifier.Quiet = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        return (stdout.ToString(), stderr.ToString());
    }

    private sealed class EndlessContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.Delay(Timeout.Infinite);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context,
            CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
