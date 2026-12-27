using System.Net;
using System.Text.RegularExpressions;
using Azure.Identity;
using AzureCostCli.CostApi;
using Polly.Timeout;
using Spectre.Console.Cli;

namespace AzureCostCli.Infrastructure;

/// <summary>Turns an exception into a short message that says what went wrong and what to do about it.</summary>
public static partial class ErrorMessages
{
    private const string DebugHint = "Run the command again with --debug for the full details.";

    /// <summary>Writes the error to stderr, followed by the full exception when <paramref name="debug"/> is set.</summary>
    public static void Write(Exception exception, bool debug)
    {
        Console.Error.WriteLine($"Error: {Describe(exception)}");

        if (debug)
            Console.Error.WriteLine(exception);
        else if (exception is not CommandRuntimeException) // Invalid input has no further details
            Console.Error.WriteLine(DebugHint);
    }

    /// <summary>Describes the error. Causes that the exception does not prove are not mentioned.</summary>
    public static string Describe(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            var description = current switch
            {
                AzureApiException apiException => DescribeApiError(apiException),
                AuthenticationFailedException => DescribeSignInError(current),
                TimeoutRejectedException or TimeoutException =>
                    "Azure did not answer in time. Try a shorter period, or allow more time per request with --httpTimeout.",
                HttpRequestException requestException => DescribeNetworkError(requestException),
                _ => null
            };

            if (description != null) return description;
        }

        return exception.InnerException == null
            ? exception.Message
            : $"{exception.Message} ({exception.InnerException.Message})";
    }

    private static string DescribeApiError(AzureApiException exception)
    {
        var status = (int)exception.StatusCode!.Value;
        var advice = exception.StatusCode switch
        {
            // Such as AccountCostDisabled: an administrator has to turn on the view of costs, a role does not help.
            _ when exception.Code?.EndsWith("CostDisabled", StringComparison.OrdinalIgnoreCase) == true =>
                "Viewing costs is turned off for this scope. Ask the billing administrator to turn it on.",
            HttpStatusCode.Unauthorized =>
                "Azure did not accept your sign-in. Run 'az login', and check that you use the tenant of this subscription " +
                "('az login --tenant <tenant>').",
            HttpStatusCode.Forbidden =>
                "You have no access to this data. Check that you have the Cost Management Reader or Reader role on the scope.",
            HttpStatusCode.TooManyRequests => DescribeThrottling(exception.RetryAfter),
            HttpStatusCode.NotFound =>
                "Azure could not find this. Check the subscription, resource group or billing account.",
            HttpStatusCode.BadRequest => "Azure did not accept the request.",
            _ when status >= 500 => $"Azure has a problem (status {status}). Try again later.",
            _ => $"Azure returned an error (status {status})."
        };

        var details = string.Join(": ", new[] { exception.Code, exception.AzureMessage }.Where(x => x != null));
        return details.Length == 0 ? advice : $"{advice}{Environment.NewLine}Azure says: {details}";
    }

    private static string DescribeThrottling(TimeSpan? retryAfter)
    {
        var wait = retryAfter switch
        {
            null => "Wait a minute",
            { TotalSeconds: <= 120 } => $"Wait {Math.Ceiling(retryAfter.Value.TotalSeconds)} seconds",
            _ => $"Wait {Math.Ceiling(retryAfter.Value.TotalMinutes)} minutes"
        };

        return $"Azure limits the number of requests, and this limit is reached. {wait} and try again. " +
               "A shorter period or fewer runs also helps.";
    }

    private static string DescribeSignInError(Exception exception)
    {
        // Entra ID puts a code in the message, which can also be in an inner exception.
        var match = SignInErrorCode().Match(exception.ToString());
        if (!match.Success)
        {
            return exception is CredentialUnavailableException
                ? "No Azure sign-in found. Run 'az login' first."
                : "Signing in to Azure failed. Run 'az login' and try again.";
        }

        var code = match.Value;
        return code switch
        {
            // The secret, certificate or ID of a service principal is wrong or expired.
            "AADSTS700016" or "AADSTS7000215" or "AADSTS7000222" or "AADSTS700027" =>
                $"Azure did not accept the credentials of the application ({code}). " +
                "Check its client ID, tenant ID and secret or certificate.",
            // Blocked by a conditional access policy.
            "AADSTS53000" or "AADSTS53001" or "AADSTS53002" or "AADSTS53003" or "AADSTS53004" =>
                $"A conditional access policy blocks this sign-in ({code}). Run 'az login' to sign in again. " +
                "If that does not help, ask your administrator which conditions apply.",
            // The session has expired, was revoked, or needs multi-factor authentication.
            "AADSTS50058" or "AADSTS50072" or "AADSTS50074" or "AADSTS50076" or "AADSTS50078" or "AADSTS50079"
                or "AADSTS50132" or "AADSTS50133" or "AADSTS50173" or "AADSTS70043" or "AADSTS70044"
                or "AADSTS700081" or "AADSTS700082" or "AADSTS700084" =>
                $"Azure needs you to sign in again ({code}). Run 'az login' and try again.",
            _ => $"Signing in to Azure failed ({code}). Run 'az login' to sign in again. " +
                 $"See https://login.microsoftonline.com/error?code={code["AADSTS".Length..]} for the meaning of this code."
        };
    }

    private static string DescribeNetworkError(HttpRequestException exception) => exception.HttpRequestError switch
    {
        HttpRequestError.SecureConnectionError =>
            $"Could not set up a secure connection to Azure. Check your proxy and certificates. ({exception.Message})",
        _ => $"The connection to Azure failed. Check your network connection, VPN and proxy. ({exception.Message})"
    };

    [GeneratedRegex(@"AADSTS\d+")]
    private static partial Regex SignInErrorCode();
}
