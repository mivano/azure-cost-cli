using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Identity;
using AzureCostCli.Commands;
using AzureCostCli.Infrastructure;
using Polly.Timeout;
using Spectre.Console;
using Spectre.Console.Json;

namespace AzureCostCli.CostApi;

public class AzureCostApiRetriever : ICostRetriever
{
    private readonly HttpClient _client;
    private readonly TokenCredential _credential;
    private bool _tokenRetrieved;
    private bool _useSeparateQueries;

    public string CostApiAddress { get; set; }
    public TimeSpan HttpTimeout { get; set; } = TimeSpan.FromSeconds(100); // same as the .net core default
    public Exception? ForecastError { get; private set; }
    public bool ForecastLacksUsd { get; private set; }

    public enum DimensionNames
    {
        PublisherType,
        ResourceGroupName,
        ResourceLocation,
        ResourceId,
        ServiceName,
        ServiceTier,
        ServiceFamily,
        InvoiceId,
        CustomerName,
        PartnerName,
        ResourceType,
        ChargeType,
        BillingPeriod,
        MeterCategory,
        MeterSubCategory,
        // Add more dimension names as needed
    }

    // Use the DefaultAzureCredential, but try the AzureCliCredential first
    public AzureCostApiRetriever(IHttpClientFactory httpClientFactory)
        : this(httpClientFactory, new ChainedTokenCredential(new AzureCliCredential(), new DefaultAzureCredential()))
    {
    }

    internal AzureCostApiRetriever(IHttpClientFactory httpClientFactory, TokenCredential credential)
    {
        _client = httpClientFactory.CreateClient("CostApi");
        _credential = credential;
    }

    /// <summary>
    /// Translates deprecated timeframe values (TheLastMonth, TheLastBillingMonth) into Custom
    /// timeframes with explicit date ranges, since the Azure Cost Management API no longer supports them.
    /// The <paramref name="today"/> parameter ensures consistent date resolution across multiple API calls.
    /// </summary>
    internal static (TimeframeType TimeFrame, DateOnly From, DateOnly To) ResolveTimeframe(
        TimeframeType timeFrame, DateOnly from, DateOnly to, DateOnly today)
    {
        switch (timeFrame)
        {
            case TimeframeType.TheLastMonth:
            case TimeframeType.TheLastBillingMonth:
                var lastMonthStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
                var lastMonthEnd = lastMonthStart.AddMonths(1).AddDays(-1);
                return (TimeframeType.Custom, lastMonthStart, lastMonthEnd);
            default:
                return (timeFrame, from, to);
        }
    }

    private async Task RetrieveToken(bool includeDebugOutput)
    {
        if (_tokenRetrieved)
            return;

        if (includeDebugOutput)
            AnsiConsole.WriteLine($"Using token credential: {_credential.GetType().Name} to fetch a token.");

        var token = await _credential.GetTokenAsync(new TokenRequestContext(new[]
            { $"{CostApiAddress}.default" }), CancellationToken.None);

        if (includeDebugOutput)
            AnsiConsole.WriteLine($"Token retrieved and expires at: {token.ExpiresOn}");

        // Set as the bearer token for the HTTP client
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

        _tokenRetrieved = true;
    }


    private object? GenerateFilters(string[]? filterArgs)
    {
        if (filterArgs == null || filterArgs.Length == 0)
            return null;

        var filters = new List<object>();
        foreach (var arg in filterArgs)
        {
            var filterParts = arg.Split('=');
            var name = filterParts[0];
            var values = filterParts[1].Split(';');

            // Define default filter dictionary
            var filterDict = new Dictionary<string, object>()
            {
                { "Name", name },
                { "Operator", "In" },
                { "Values", new List<string>(values) }
            };

            // Decide if this is a Dimension or a Tag filter
            if (Enum.IsDefined(typeof(DimensionNames), name))
            {
                filters.Add(new { Dimensions = filterDict });
            }
            else
            {
                filters.Add(new { Tags = filterDict });
            }
        }

        if (filters.Count > 1)
            return new
            {
                And = filters
            };
        else
            return filters[0];
    }

    private Uri DeterminePath(Scope scope, string path)
    {
        // return the scope.ScopePath combined with the path
        return new Uri(scope.ScopePath + path, UriKind.Relative);

    }

    private async Task<QueryResponse> ExecutePagedCallToCostApi(bool includeDebugOutput, object? payload, Uri uri)
    {
        var combinedResponse = new QueryResponse { properties = new Properties { rows = new List<JsonElement>() } };

        Uri? nextUri = uri;

        while (nextUri != null)
        {
            var content = await ExecuteQueryPage(includeDebugOutput, payload, nextUri);

            combinedResponse.properties.columns ??= content.properties.columns;
            combinedResponse.Combine(content);

            nextUri = string.IsNullOrEmpty(content.properties.nextLink) ? null : new Uri(content.properties.nextLink);
        }

        return combinedResponse;
    }

    private async Task<QueryResponse> ExecuteQueryPage(bool includeDebugOutput, object? payload, Uri uri) =>
        await ExecuteTypedCallToCostApi<QueryResponse>(includeDebugOutput, payload, uri)
        ?? throw new Exception("Failed to deserialize the response from the API.");

    private async Task<T?> ExecuteTypedCallToCostApi<T>(bool includeDebugOutput, object? payload, Uri uri)
        where T : class
    {
        var response = await ExecuteCallToCostApi(includeDebugOutput, payload, uri);

        // A successful status, but without a body to read.
        if (response.StatusCode == HttpStatusCode.NoContent)
            throw new AzureApiException(response.StatusCode);

        var content = await response.Content.ReadFromJsonAsync<T>();
        return content;
    }

    private async Task<HttpResponseMessage> ExecuteCallToCostApi(bool includeDebugOutput, object? payload, Uri uri)
    {
        await RetrieveToken(includeDebugOutput);

        if (includeDebugOutput)
        {
            AnsiConsole.WriteLine($"Retrieving data from {uri} using the following payload:");
            AnsiConsole.Write(new JsonText(JsonSerializer.Serialize(payload)));
            AnsiConsole.WriteLine();
        }

        if (!string.Equals(_client.BaseAddress?.ToString(), CostApiAddress))
        {
            _client.BaseAddress = new Uri(CostApiAddress);
        }

        var options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        using var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, uri);
        if (payload != null)
            request.Content = JsonContent.Create(payload, options: options);
        request.Options.Set(PollyExtensions.AttemptTimeout, HttpTimeout);

        var response = await _client.SendAsync(request);

        if (includeDebugOutput)
        {
            AnsiConsole.WriteLine(
                $"Response status code is {response.StatusCode} and got payload size of {response.Content.Headers.ContentLength}");
            if (!response.IsSuccessStatusCode)
            {
                AnsiConsole.WriteLine($"Response content: {await response.Content.ReadAsStringAsync()}");
            }
        }

        await AzureApiException.ThrowIfFailed(response);
        return response;
    }

    public async Task<IEnumerable<CostItem>> RetrieveCosts(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var filters = GenerateFilters(filter);
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "Daily",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                filter = filters,
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                }
            }
        };

        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostItem>();
        foreach (var row in content.properties.rows)
        {
            var date = DateOnly.ParseExact(row[2].ToString(), "yyyyMMdd", CultureInfo.InvariantCulture);
            var value = double.Parse(row[0].ToString(), CultureInfo.InvariantCulture);
            var valueUsd = double.Parse(row[1].ToString(), CultureInfo.InvariantCulture);

            var currency = row[3].ToString();

            var costItem = new CostItem(date, value, valueUsd, currency);
            items.Add(costItem);
        }

        return items;
    }



    public async Task<IEnumerable<CostNamedItem>> RetrieveCostByServiceName(bool includeDebugOutput,
        Scope scope, string[] filter, MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "None",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                },
                grouping = new[]
                {
                    new
                    {
                        type = "Dimension",
                        name = "ServiceName"
                    }
                },
                filter = GenerateFilters(filter)
            }
        };
        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostNamedItem>();
        foreach (var row in content.properties.rows)
        {
            var serviceName = row[2].ToString();
            var value = double.Parse(row[0].ToString(), CultureInfo.InvariantCulture);
            var valueUsd = double.Parse(row[1].ToString(), CultureInfo.InvariantCulture);

            var currency = row[3].ToString();

            var costItem = new CostNamedItem(serviceName, value, valueUsd, currency);
            items.Add(costItem);
        }

        return items;
    }

    public async Task<IEnumerable<CostNamedItem>> RetrieveCostByLocation(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "None",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                },
                grouping = new[]
                {
                    new
                    {
                        type = "Dimension",
                        name = "ResourceLocation"
                    }
                },
                filter = GenerateFilters(filter)
            }
        };
        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostNamedItem>();
        foreach (var row in content.properties.rows)
        {
            var location = row[2].ToString();
            var value = double.Parse(row[0].ToString(), CultureInfo.InvariantCulture);
            var valueUsd = double.Parse(row[1].ToString(), CultureInfo.InvariantCulture);

            var currency = row[3].ToString();

            var costItem = new CostNamedItem(location, value, valueUsd, currency);
            items.Add(costItem);
        }

        return items;
    }

    public async Task<IEnumerable<CostNamedItem>> RetrieveCostByResourceGroup(bool includeDebugOutput,
        Scope scope, string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "None",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                },
                grouping = new[]
                {
                    new
                    {
                        type = "Dimension",
                        name = "ResourceGroupName"
                    },
                    new
                    {
                        type = "Dimension",
                        name = "ChargeType"
                    }
                },
                filter = GenerateFilters(filter)
            }
        };
        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostNamedItem>();
        foreach (var row in content.properties.rows)
        {
            var resourceGroupName = row[2].ToString();
            var value = double.Parse(row[0].ToString(), CultureInfo.InvariantCulture);
            var valueUsd = double.Parse(row[1].ToString(), CultureInfo.InvariantCulture);

            var currency = row[4].ToString();

            var costItem = new CostNamedItem(resourceGroupName, value, valueUsd, currency);
            items.Add(costItem);
        }

        return items;
    }

    public async Task<CostBreakdown?> TryRetrieveCostBreakdown(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        // Billing scopes can hold many subscriptions. Microsoft advises fewer groupings there, as such a query can time out.
        if (_useSeparateQueries || !scope.IsSubscriptionBased)
            return null;

        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                // Without a row for each day, the size does not depend on the length of the period.
                granularity = "None",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                },
                grouping = new[] { "ServiceName", "ResourceLocation", "ResourceGroupName", "ChargeType" }
                    .Select(name => new { type = "Dimension", name })
                    .ToArray(),
                filter = GenerateFilters(filter)
            }
        };

        CostBreakdown? breakdown = null;
        try
        {
            var content = await ExecuteQueryPage(includeDebugOutput, payload, uri);

            // With more than one page, three small queries are cheaper than all pages of this one.
            if (string.IsNullOrEmpty(content.properties.nextLink))
                breakdown = AggregateBreakdown(content.properties.rows);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or HttpRequestException
                                   {
                                       // No connection, no access or too many requests: more queries do not help.
                                       StatusCode: null or (> HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError)
                                   }))
        {
            // The query can be too heavy, or the response is empty or has another shape than expected.
            // If something else is wrong, the separate queries report it.
            if (includeDebugOutput)
                AnsiConsole.WriteLine($"The combined query failed: {ex.Message}");
        }

        // The next period, such as in a diff, most likely has the same problem.
        _useSeparateQueries = breakdown == null;

        if (_useSeparateQueries && includeDebugOutput)
            AnsiConsole.WriteLine("Using a separate query for service name, location and resource group.");

        return breakdown;
    }

    /// <summary>
    /// Adds up the rows (cost, cost in USD, service, location, resource group, charge type, currency) to the same items
    /// as the separate queries. Returns <c>null</c> when it is not certain that the items would be the same.
    /// </summary>
    internal static CostBreakdown? AggregateBreakdown(IReadOnlyCollection<JsonElement> rows)
    {
        const int service = 2, location = 3, resourceGroup = 4, chargeType = 5, currency = 6;

        // Azure decides which names are equal. When names only differ in casing, or are both null and empty,
        // we do not know if it would return them as one item or as several.
        foreach (var column in new[] { service, location, resourceGroup })
        {
            var names = rows.Select(row => row[column]).ToList();
            if (names.Select(name => name.GetRawText()).Distinct(StringComparer.Ordinal).Count() !=
                names.Select(name => name.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).Count())
                return null;
        }

        return new CostBreakdown(
            Aggregate(service),
            Aggregate(location),
            // The separate query also has a row for each charge type.
            Aggregate(resourceGroup, chargeType))
        {
            Rows = rows.Select(row => new CostNamedItem(row[service].ToString(), row[0].GetDouble(), row[1].GetDouble(), row[currency].ToString())).ToList()
        };

        List<CostNamedItem> Aggregate(int nameColumn, int? extraColumn = null) => rows
            .GroupBy(row => (
                Name: row[nameColumn].ToString(),
                Extra: extraColumn == null ? null : row[extraColumn.Value].ToString(),
                Currency: row[currency].ToString()))
            // Azure returns the items sorted by name.
            .OrderBy(group => group.Key.Name, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Extra, StringComparer.Ordinal)
            .Select(group => new CostNamedItem(
                group.Key.Name,
                group.Sum(row => row[0].GetDouble()),
                group.Sum(row => row[1].GetDouble()),
                group.Key.Currency))
            .ToList();
    }

    public async Task<IEnumerable<CostNamedItem>> RetrieveCostBySubscription(bool includeDebugOutput,
       Scope scope, string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "None",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                },
                grouping = new[]
                {
                    new
                    {
                        type = "Dimension",
                        name = "SubscriptionName"
                    },
                    new
                    {
                        type = "Dimension",
                        name = "ChargeType"
                    }
                },
                filter = GenerateFilters(filter)
            }
        };
        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostNamedItem>();
        foreach (var row in content.properties.rows)
        {
            var subscriptionName = row[2].ToString();
            var value = double.Parse(row[0].ToString(), CultureInfo.InvariantCulture);
            var valueUsd = double.Parse(row[1].ToString(), CultureInfo.InvariantCulture);

            var currency = row[4].ToString();

            var costItem = new CostNamedItem(subscriptionName, value, valueUsd, currency);
            items.Add(costItem);
        }

        return items;
    }

    /// <summary>
    /// Parses the tag strings returned by the Cost Management API ("key":"value") into a dictionary.
    /// The quote-colon-quote sequence separates key and value, so keys and values may contain colons (URLs, timestamps, \"app:owner\").
    /// </summary>
    internal static Dictionary<string, string> ParseTags(IEnumerable<JsonElement> tagsArray)
    {
        var tags = new Dictionary<string, string>();

        foreach (var tagElement in tagsArray)
        {
            var tagString = tagElement.GetString();
            if (string.IsNullOrEmpty(tagString)) continue;

            // The API returns "key":"value". Prefer the quote-colon-quote separator so keys and values
            // may both contain colons; fall back to the first colon for unquoted input.
            var index = tagString.IndexOf("\":\"", StringComparison.Ordinal);
            var separatorLength = 3;
            if (index < 0)
            {
                index = tagString.IndexOf(':');
                separatorLength = 1;
            }

            if (index <= 0) continue; // Not in the format "key:value"

            var key = tagString.Substring(0, index).Trim('"');
            var value = tagString.Substring(index + separatorLength).Trim('"');
            if (key.Length == 0) continue;
            tags[key] = value;
        }

        return tags;
    }

    public async Task<IEnumerable<CostDailyItem>> RetrieveDailyCost(bool includeDebugOutput,
        Scope scope, string[] filter, MetricType metric, string dimension,
        TimeframeType timeFrame, DateOnly from, DateOnly to, bool includeTags)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "Daily",
                include = includeTags ? new[] { "Tags" } : null,
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                sorting = new[]
                {
                    new
                    {
                        direction = "Ascending",
                        name = "UsageDate"
                    }
                },
                grouping = new[]
                {
                    new
                    {
                        type = "Dimension",
                        name = dimension
                    },
                    new
                    {
                        type = "Dimension",
                        name = "ChargeType"
                    }
                },
                filter = GenerateFilters(filter)
            }
        };
        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostDailyItem>();
        foreach (var row in content.properties.rows)
        {
            var resourceGroupName = row[3].ToString();
            var date = DateOnly.ParseExact(row[2].ToString(), "yyyyMMdd", CultureInfo.InvariantCulture);

            var value = double.Parse(row[0].ToString(), CultureInfo.InvariantCulture);
            var valueUsd = double.Parse(row[1].ToString(), CultureInfo.InvariantCulture);

            // if includeTags is true, row[5] is the tag, and row[6] is the currency, otherwise row[5] is the currency
            var currency = row[5].ToString();
            Dictionary<string, string>? tags = null;

            // if includeTags is true, switch the value between currency and tags
            // that's the order how the API REST exposes the resultset
            if (includeTags)
            {
                var tagsArray = row[5].EnumerateArray().ToArray();

                tags = ParseTags(tagsArray);
                currency = row[6].ToString();
            }

            var costItem = new CostDailyItem(date, resourceGroupName, value, valueUsd, currency, tags);
            items.Add(costItem);
        }

        return items;
    }



    public async Task<Subscription> RetrieveSubscription(bool includeDebugOutput, Guid subscriptionId)
    {
        var uri = new Uri(
            $"/subscriptions/{subscriptionId}/?api-version=2019-11-01",
            UriKind.Relative);

        var content = await ExecuteTypedCallToCostApi<Subscription>(includeDebugOutput, null, uri);

        if (includeDebugOutput)
        {
            var json = JsonSerializer.Serialize(content, new JsonSerializerOptions { WriteIndented = true });
            AnsiConsole.WriteLine("Retrieved subscription details:");
            AnsiConsole.Write(new JsonText(json));
            AnsiConsole.WriteLine();
        }

        return content;
    }

    public async Task<IEnumerable<CostItem>> RetrieveForecastedCosts(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/forecast?api-version=2021-10-01&$top=5000");

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        object CreatePayload(bool includeUsd) => new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "Daily",
                aggregation = includeUsd
                    ? new { totalCost = Sum("Cost"), totalCostUSD = Sum("CostUSD") }
                    : (object)new { totalCost = Sum("Cost") },
                filter = GenerateFilters(filter),
                sorting = new[]
                {
                    new
                    {
                        direction = "ascending",
                        name = "UsageDate"
                    }
                }
            }
        };

        static object Sum(string column) => new { name = column, function = "Sum" };

        var items = new List<CostItem>();
        ForecastError = null;
        ForecastLacksUsd = false;

        try
        {
            // Allow this one to fail, as it is not supported for all subscriptions
            QueryResponse content;
            try
            {
                content = await ExecutePagedCallToCostApi(includeDebugOutput, CreatePayload(includeUsd: true), uri);
            }
            catch (AzureApiException e) when (e.StatusCode == HttpStatusCode.BadRequest && !IsNoForecast(e))
            {
                // In case Azure has no dollars for this scope: a forecast in the billing currency is still useful
                content = await ExecutePagedCallToCostApi(includeDebugOutput, CreatePayload(includeUsd: false), uri);
            }

            items.AddRange(ParseForecast(content.properties, out var lacksUsd));
            ForecastLacksUsd = lacksUsd;
        }
        catch (Exception ex)
        {
            if (!IsNoForecast(ex))
                ForecastError = ex;

            // The costs are still useful without a forecast, but do tell when it is missing for a temporary reason
            if (ex is TimeoutRejectedException or HttpRequestException
                {
                    StatusCode: null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError
                })
            {
                WaitNotifier.Write($"Warning: there is no forecast. {ErrorMessages.Describe(ex)}");
            }

            // Eat exception, we log anyway with the debug output
            if (includeDebugOutput)
            {
                AnsiConsole.WriteException(ex);
                AnsiConsole.WriteLine("Ignoring this exception, as it is not supported for all subscriptions.");
            }
        }

        return items;
    }

    /// <summary>Whether this is how Azure says that it has no forecast: status 204, or this code for a period in the past.</summary>
    private static bool IsNoForecast(Exception exception) =>
        exception is AzureApiException { StatusCode: HttpStatusCode.NoContent } or AzureApiException { Code: "CantForecastOnThePast" };

    /// <summary>
    /// Finds the columns by name, as their order is not documented. The costs can be in a column Cost or PreTaxCost.
    /// </summary>
    /// <param name="lacksUsd">Whether the amounts in dollars are missing. Then these are 0, never the billing amount.</param>
    private static List<CostItem> ParseForecast(Properties properties, out bool lacksUsd)
    {
        int Find(string name) => Array.FindIndex(properties.columns ?? [],
            c => c.name?.EndsWith(name, StringComparison.OrdinalIgnoreCase) == true);

        static int OrDefault(int index, int defaultIndex) => index >= 0 ? index : defaultIndex;

        var costColumn = OrDefault(Find("Cost"), 0);
        var dateColumn = OrDefault(Find("UsageDate"), 1);
        var currencyColumn = OrDefault(Find("Currency"), 3);
        var usdColumn = Find("CostUSD");

        var items = new List<CostItem>();
        lacksUsd = false;
        foreach (var row in properties.rows)
        {
            var date = DateOnly.ParseExact(row[dateColumn].ToString(), "yyyyMMdd", CultureInfo.InvariantCulture);
            var cost = double.Parse(row[costColumn].ToString(), CultureInfo.InvariantCulture);
            var currency = row[currencyColumn].ToString();

            double? costUsd = UsdCosts.IsUsd(currency) ? cost
                : usdColumn >= 0 && row[usdColumn].ValueKind == JsonValueKind.Number ? row[usdColumn].GetDouble()
                : null;

            lacksUsd |= costUsd == null;
            items.Add(new CostItem(date, cost, costUsd ?? 0, currency));
        }

        lacksUsd |= UsdCosts.TryFindMissing(items.Select(i => (i.Currency, i.Cost, i.CostUsd)), out _);
        return items;
    }

    public async Task<IEnumerable<CostResourceItem>> RetrieveCostForResources(bool includeDebugOutput,
        Scope scope, string[] filter, MetricType metric, bool excludeMeterDetails, TimeframeType timeFrame,
        DateOnly from, DateOnly to)
    {
        var rows = await QueryResourceRows(includeDebugOutput, scope, filter, metric, excludeMeterDetails, timeFrame, from, to);
        return excludeMeterDetails ? CostResourceAggregator.AggregateByResource(rows) : rows;
    }

    public Task<IEnumerable<CostResourceItem>> RetrieveCostRowsForTags(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        QueryResourceRows(includeDebugOutput, scope, filter, metric, excludeMeterDetails: true, timeFrame, from, to);

    private async Task<IEnumerable<CostResourceItem>> QueryResourceRows(bool includeDebugOutput, Scope scope,
        string[] filter, MetricType metric, bool excludeMeterDetails, TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.CostManagement/query?api-version=2023-03-01&$top=5000");

        object grouping;
        if (excludeMeterDetails == false)
            grouping = new[]
            {
                new
                {
                    type = "Dimension",
                    name = "ResourceId"
                },
                new
                {
                    type = "Dimension",
                    name = "ResourceType"
                },
                new
                {
                    type = "Dimension",
                    name = "ResourceLocation"
                },
                new
                {
                    type = "Dimension",
                    name = "ChargeType"
                },
                new
                {
                    type = "Dimension",
                    name = "ResourceGroupName"
                },
                new
                {
                    type = "Dimension",
                    name = "PublisherType"
                },
                new
                {
                    type = "Dimension",
                    name = "MeterCategory"
                },
                new
                {
                    type = "Dimension",
                    name = "MeterSubcategory"
                },
                new
                {
                    type = "Dimension",
                    name = "Meter"
                }
            };
        else
        {
            grouping = new[]
            {
                new
                {
                    type = "Dimension",
                    name = "ResourceId"
                },
                new
                {
                    type = "Dimension",
                    name = "ResourceType"
                },
                new
                {
                    type = "Dimension",
                    name = "ResourceLocation"
                },
                new
                {
                    type = "Dimension",
                    name = "ChargeType"
                },
                new
                {
                    type = "Dimension",
                    name = "ResourceGroupName"
                },
                new
                {
                    type = "Dimension",
                    name = "PublisherType"
                }
            };
        }

        var resolved = ResolveTimeframe(timeFrame, from, to, DateOnly.FromDateTime(DateTime.UtcNow));
        var payload = new
        {
            type = metric.ToString(),
            timeframe = resolved.TimeFrame.ToString(),
            timePeriod = resolved.TimeFrame == TimeframeType.Custom
                ? new
                {
                    from = resolved.From.ToString("yyyy-MM-dd"),
                    to = resolved.To.ToString("yyyy-MM-dd")
                }
                : null,
            dataSet = new
            {
                granularity = "None",
                aggregation = new
                {
                    totalCost = new
                    {
                        name = "Cost",
                        function = "Sum"
                    },
                    totalCostUSD = new
                    {
                        name = "CostUSD",
                        function = "Sum"
                    }
                },
                include = new[] { "Tags" },
                filter = GenerateFilters(filter),
                grouping = grouping,
            }
        };
        var content = await ExecutePagedCallToCostApi(includeDebugOutput, payload, uri);

        var items = new List<CostResourceItem>();
        foreach (JsonElement row in content.properties.rows)
        {
            double cost = row[0].GetDouble();
            double costUSD = row[1].GetDouble();
            string resourceId = row[2].GetString();
            string resourceType = row[3].GetString();
            string resourceLocation = row[4].GetString();
            string chargeType = row[5].GetString();
            string resourceGroupName = row[6].GetString();
            string publisherType = row[7].GetString();

            string serviceName = excludeMeterDetails ? null : row[8].GetString();
            string serviceTier = excludeMeterDetails ? null : row[9].GetString();
            string meter = excludeMeterDetails ? null : row[10].GetString();

            int tagsColumn = excludeMeterDetails ? 8 : 11;
            // Assuming row[tagsColumn] contains the tags array
            var tagsArray = row[tagsColumn].EnumerateArray().ToArray();

            var tags = ParseTags(tagsArray);

            int currencyColumn = excludeMeterDetails ? 9 : 12;
            string currency = row[currencyColumn].GetString();

            CostResourceItem item = new CostResourceItem(cost, costUSD, resourceId, resourceType, resourceLocation,
                chargeType, resourceGroupName, publisherType, serviceName, serviceTier, meter, tags, currency);

            items.Add(item);
        }

        return items;
    }

    public async Task<IEnumerable<UsageDetails>> RetrieveUsageDetails(bool includeDebugOutput,
        Scope scope, string filter, DateOnly from, DateOnly to)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.Consumption/usageDetails?api-version=2023-05-01&$expand=meterDetails&metric=usage&$top=5000");

        filter = (!string.IsNullOrWhiteSpace(filter)
            ? filter + " AND "
            : "") + "properties/usageStart ge '" + from.ToString("yyyy-MM-dd") + "' and properties/usageEnd le '" +
                 to.ToString("yyyy-MM-dd") + "'";


        uri = new Uri($"{uri}&$filter={filter}", UriKind.Relative);

        var items = new List<UsageDetails>();

        while (uri != null)
        {
            var payload = await ExecuteTypedCallToCostApi<UsageDetailsResponse>(includeDebugOutput, null, uri);

            items.AddRange(payload.value);
            uri = payload.nextLink != null ? new Uri(payload.nextLink, UriKind.RelativeOrAbsolute) : null;
        }

        return items;
    }

    /// <summary>
    /// Parses a date of a budget, such as "2026-01-01T00:00:00Z", as UTC. A plain DateTime.Parse converts it to local time,
    /// which moves the date a day back west of UTC.
    /// </summary>
    internal static DateTime ParseBudgetDate(string? value) =>
        DateTime.Parse(value!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public async Task<IEnumerable<BudgetItem>> RetrieveBudgets(bool includeDebugOutput, Scope scope)
    {
        var uri = DeterminePath(scope, "/providers/Microsoft.Consumption/budgets/?api-version=2021-10-01");

        var response = await ExecuteCallToCostApi(includeDebugOutput, null, uri);

        var json = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = root.GetProperty("value");

        List<BudgetItem> budgetItems = new List<BudgetItem>();

        foreach (var item in items.EnumerateArray())
        {
            var properties = item.GetProperty("properties");

            var id = item.GetProperty("id").GetString();
            var name = item.GetProperty("name").GetString();
            var amount = properties.GetProperty("amount").GetDouble();
            var timeGrain = properties.GetProperty("timeGrain").GetString();

            var timePeriod = properties.GetProperty("timePeriod");
            var startDate = ParseBudgetDate(timePeriod.GetProperty("startDate").GetString());
            var endDate = ParseBudgetDate(timePeriod.GetProperty("endDate").GetString());

            double? currentSpendAmount = null;
            string currentSpendCurrency = null;
            if (properties.TryGetProperty("currentSpend", out var currentSpend) && currentSpend.ValueKind == JsonValueKind.Object)
            {
                currentSpendAmount = currentSpend.GetProperty("amount").GetDouble();
                currentSpendCurrency = currentSpend.GetProperty("unit").GetString();
            }

            double? forecastAmount = null;
            string forecastCurrency = null;
            if (properties.TryGetProperty("forecastSpend", out var forecastSpend) && forecastSpend.ValueKind == JsonValueKind.Object)
            {
                forecastAmount = forecastSpend.GetProperty("amount").GetDouble();
                forecastCurrency = forecastSpend.GetProperty("unit").GetString();
            }

            List<Notification> notifications = [];
            if (properties.TryGetProperty("notifications", out var notificationsElement) && notificationsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var notificationProperty in notificationsElement.EnumerateObject())
                {
                    var enabled = notificationProperty.Value.GetProperty("enabled").GetBoolean();
                    var operatorValue = notificationProperty.Value.GetProperty("operator").GetString();
                    var threshold = notificationProperty.Value.GetProperty("threshold").GetDouble();

                    // Contacts that are not set can be absent or null.
                    List<string> GetContacts(string name) =>
                        notificationProperty.Value.TryGetProperty(name, out var contacts) && contacts.ValueKind == JsonValueKind.Array
                            ? contacts.EnumerateArray().Select(x => x.GetString()).ToList()
                            : [];

                    var notification = new Notification(notificationProperty.Name, enabled, operatorValue, threshold,
                        GetContacts("contactEmails"), GetContacts("contactRoles"), GetContacts("contactGroups"));

                    notifications.Add(notification);
                }
            }

            var budgetItem = new BudgetItem(name, id, amount, timeGrain, startDate, endDate, currentSpendAmount,
                currentSpendCurrency, forecastAmount, forecastCurrency, notifications)
            {
                HasFilter = properties.TryGetProperty("filter", out var filter) &&
                            filter.ValueKind == JsonValueKind.Object && filter.EnumerateObject().Any()
            };
            budgetItems.Add(budgetItem);
        }

        return budgetItems;
    }
}

public class UsageDetailsResponse
{
    public UsageDetails[] value { get; set; }
    public string? nextLink { get; set; }
}

public class UsageDetails
{
    public string kind { get; set; }
    public string id { get; set; }
    public string name { get; set; }
    public string type { get; set; }
    public Dictionary<string, string> tags { get; set; }
    public UsageProperties properties { get; set; }
}

public class UsageProperties
{
    public string billingPeriodStartDate { get; set; }
    public string billingPeriodEndDate { get; set; }
    public string billingProfileId { get; set; }
    public string billingProfileName { get; set; }
    public string subscriptionId { get; set; }
    public string subscriptionName { get; set; }
    public string date { get; set; }
    public string product { get; set; }
    public string meterId { get; set; }
    public double quantity { get; set; }
    public double effectivePrice { get; set; }
    public double cost { get; set; }
    public double unitPrice { get; set; }
    public string billingCurrency { get; set; }
    public string resourceLocation { get; set; }
    public string consumedService { get; set; }
    public string resourceId { get; set; }
    public string resourceName { get; set; }
    public string additionalInfo { get; set; }
    public string resourceGroup { get; set; }
    public string offerId { get; set; }
    public bool isAzureCreditEligible { get; set; }
    public string publisherType { get; set; }
    public string chargeType { get; set; }
    public string frequency { get; set; }
    public MeterDetails meterDetails { get; set; }
}

public class MeterDetails
{
    public string meterName { get; set; }
    public string meterCategory { get; set; }
    public string meterSubCategory { get; set; }
    public string unitOfMeasure { get; set; }
}