using System.Net;
using System.Text.Json;
using AzureCostCli.Infrastructure;

namespace AzureCostCli.CostApi;

/// <summary>An error response of an Azure API, including the code and message from its JSON body.</summary>
public class AzureApiException : HttpRequestException
{
    /// <summary>The error code of Azure, such as AuthorizationFailed.</summary>
    public string? Code { get; }

    /// <summary>The error message of Azure.</summary>
    public string? AzureMessage { get; }

    /// <summary>How long Azure asks to wait before the next request.</summary>
    public TimeSpan? RetryAfter { get; }

    public AzureApiException(HttpStatusCode statusCode, string? code = null, string? azureMessage = null,
        TimeSpan? retryAfter = null)
        : base($"Azure returned status {(int)statusCode} ({statusCode}). {code} {azureMessage}".TrimEnd(), null, statusCode)
    {
        Code = code;
        AzureMessage = azureMessage;
        RetryAfter = retryAfter;
    }

    /// <summary>Throws when the response is not successful.</summary>
    public static async Task ThrowIfFailed(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;

        var (code, message) = ParseError(await response.Content.ReadAsStringAsync());
        throw new AzureApiException(response.StatusCode, code, message, PollyExtensions.GetRetryAfter(response));
    }

    // The body is normally {"error":{"code":"...","message":"..."}}, but some services leave out the outer object.
    internal static (string? Code, string? Message) ParseError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var error = GetProperty(document.RootElement, "error") ?? document.RootElement;
            return (GetString(error, "code"), GetString(error, "message"));
        }
        catch (JsonException)
        {
            return (null, null); // Not JSON, such as the HTML page of a proxy
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        GetProperty(element, name) is { ValueKind: JsonValueKind.String } value &&
        !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static JsonElement? GetProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        return null;
    }
}
