using System.Diagnostics;
using System.Net;
using Azure.Identity;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using Polly.Timeout;
using Shouldly;
using Xunit;

namespace AzureCostCli.Tests.Infrastructure;

[Collection("ConsoleOutputTests")]
public class ErrorMessagesTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "InvalidAuthenticationTokenTenant", "az login")]
    [InlineData(HttpStatusCode.Forbidden, "AuthorizationFailed", "Cost Management Reader or Reader role")]
    [InlineData(HttpStatusCode.Forbidden, "AccountCostDisabled", "billing administrator")]
    [InlineData(HttpStatusCode.NotFound, "SubscriptionNotFound", "Check the subscription")]
    [InlineData(HttpStatusCode.BadRequest, "SubscriptionTypeNotSupported", "did not accept the request")]
    [InlineData(HttpStatusCode.TooManyRequests, "429", "Wait a minute")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "ServerTimeout", "Try again later")]
    [InlineData(HttpStatusCode.Conflict, "Conflict", "status 409")]
    public async Task ApiError_HasAdviceAndTheMessageOfAzure(HttpStatusCode statusCode, string code, string advice)
    {
        using var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent($$"""{"error":{"code":"{{code}}","message":"Text of Azure."} }""")
        };

        var exception = await Should.ThrowAsync<AzureApiException>(() => AzureApiException.ThrowIfFailed(response));
        var message = ErrorMessages.Describe(exception);

        message.ShouldContain(advice);
        message.ShouldEndWith($"Azure says: {code}: Text of Azure.");
        exception.StatusCode.ShouldBe(statusCode);
    }

    [Fact]
    public void DisabledCostView_DoesNotMentionRoles() =>
        ErrorMessages.Describe(new AzureApiException(HttpStatusCode.Forbidden, "AccountCostDisabled"))
            .ShouldNotContain("role");

    [Theory]
    [InlineData("<html>proxy</html>")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"error\":\"text\"}")]
    public void ErrorBody_InAnotherFormat_IsIgnored(string body) =>
        AzureApiException.ParseError(body).ShouldBe((null, null));

    [Fact]
    public void Throttled_SaysHowLongToWait()
    {
        ErrorMessages.Describe(new AzureApiException(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(50)))
            .ShouldContain("Wait 50 seconds");
        ErrorMessages.Describe(new AzureApiException(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromMinutes(50)))
            .ShouldContain("Wait 50 minutes");
    }

    [Theory]
    [InlineData("AADSTS50076", "sign in again (AADSTS50076)")]
    [InlineData("AADSTS700082", "sign in again (AADSTS700082)")]
    [InlineData("AADSTS53003", "conditional access policy")]
    [InlineData("AADSTS7000222", "secret or certificate")]
    [InlineData("AADSTS90002", "error?code=90002")]
    public void SignInError_UsesTheCodeOfEntraId(string code, string expected)
    {
        var exception = new AuthenticationFailedException("Azure CLI authentication failed.",
            new Exception($"ERROR: {code}: Example text."));

        ErrorMessages.Describe(exception).ShouldContain(expected);
    }

    [Fact]
    public void OtherErrors_AreDescribed()
    {
        ErrorMessages.Describe(new CredentialUnavailableException("No credentials")).ShouldContain("No Azure sign-in found");
        ErrorMessages.Describe(new TimeoutRejectedException()).ShouldContain("--httpTimeout");
        ErrorMessages.Describe(new HttpRequestException(HttpRequestError.NameResolutionError, "Unknown host"))
            .ShouldContain("Check your network connection");
        ErrorMessages.Describe(new Exception("Cannot read the file", new Exception("Bad JSON")))
            .ShouldBe("Cannot read the file (Bad JSON)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Write_ShowsTheFullExceptionOnlyWithDebug(bool debug)
    {
        var (stdout, stderr) = await PollyExtensionsTests.Capture(false, () =>
        {
            ErrorMessages.Write(new InvalidOperationException("Example"), debug);
            return Task.CompletedTask;
        });

        stdout.ShouldBeEmpty();
        stderr.ShouldStartWith("Error: Example");
        stderr.Contains(nameof(InvalidOperationException)).ShouldBe(debug);
        stderr.Contains("--debug").ShouldBe(!debug);
    }

    [Fact]
    public async Task InvalidInput_HasNoDebugHint_AndFails()
    {
        // Run the real tool in its own process, as Program.cs decides what happens with an exception.
        var startInfo = new ProcessStartInfo("dotnet",
        [
            typeof(ErrorMessages).Assembly.Location, "accumulatedCost", "-s", Guid.Empty.ToString(),
            "--from", "2024-02-01", "--to", "2024-01-01"
        ])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(startInfo)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = await process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);

        process.ExitCode.ShouldNotBe(0);
        (await stdout).ShouldBeEmpty();
        stderr.Trim().ShouldBe("Error: The from date must be before the to date.");
    }
}
