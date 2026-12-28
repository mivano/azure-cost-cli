using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AzureCostCli.Tests.CostApi;

/// <summary>Answers the requests of the real retriever and HTTP pipeline with invented data. Records waits instead of waiting.</summary>
internal sealed class FakeAzure : HttpMessageHandler
{
    public static readonly Guid SubscriptionId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly Func<string, string, HttpResponseMessage> _respond;

    /// <summary>The path and body of each request.</summary>
    public List<(string Path, string Body)> Requests { get; } = [];

    public List<TimeSpan> Waits { get; } = [];

    public FakeAzure(Func<string, string, HttpResponseMessage> respond) => _respond = respond;

    public AzureCostApiRetriever CreateRetriever() =>
        new(CreateClientFactory(), new FakeCredential()) { CostApiAddress = "https://management.azure.com/" };

    public IHttpClientFactory CreateClientFactory()
    {
        var services = new ServiceCollection();
        services.AddHttpClient("CostApi", client => client.BaseAddress = new Uri("https://management.azure.com/"))
            .AddRetryAfterPolicy(wait =>
            {
                Waits.Add(wait);
                return Task.CompletedTask;
            })
            .ConfigurePrimaryHttpMessageHandler(() => this);
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery;
        var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((path, body));
        return _respond(path, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Error(HttpStatusCode statusCode, string code, string message) =>
        Json(JsonSerializer.Serialize(new { error = new { code, message } }), statusCode);

    public static HttpResponseMessage Rows(IEnumerable<object?[]> rows, string? nextLink = null) =>
        Json(JsonSerializer.Serialize(new { properties = new { nextLink, rows } }));

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("fake", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext,
            CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }
}
