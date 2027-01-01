using System.Text.Json;
using System.Text.Json.Serialization;
using AzureCostCli.Commands;
using AzureCostCli.OutputFormatters;

namespace AzureCostCli.CostApi;

/// <summary>Returns the costs from the JSON output of an earlier run, used by --input. Never calls Azure.</summary>
public sealed class JsonCostRetriever : ICostRetriever
{
    public const string AccumulatedCost = "accumulatedCost";
    public const string DailyCosts = "dailyCosts";
    public const string CostByResource = "costByResource";
    public const string Budgets = "budgets";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private AccumulatedCostDetails? _accumulatedCost;
    private List<CostDailyItem> _dailyCosts = [];
    private List<CostResourceItem> _resources = [];
    private List<BudgetItem> _budgets = [];

    public string CostApiAddress { get; set; } = string.Empty;
    public TimeSpan HttpTimeout { get; set; }

    /// <summary>The query of the accumulated costs. Null for files of older versions, which do not contain it.</summary>
    internal CostQuery? Query { get; private set; }

    /// <summary>The dimension of the daily costs. Null for files of older versions, which do not contain it.</summary>
    internal string? Dimension { get; private set; }

    internal IReadOnlyList<CostDailyItem> DailyRows => _dailyCosts;

    internal bool HasTags => _dailyCosts.Any(c => c.Tags != null);

    /// <summary>Whether there is a row per meter. If not, the rows of each resource have been merged already.</summary>
    internal bool HasMeterDetails => _resources.Count == 0 ||
                                     _resources.Any(r => r.ServiceName != null || r.ServiceTier != null || r.Meter != null);

    /// <summary>The subscription in the resource IDs. Null when there is none, or more than one.</summary>
    internal Guid? Subscription
    {
        get
        {
            var ids = _resources.Select(r => r.ResourceId).Concat(_budgets.Select(b => b.Id))
                .Select(id => id?.Split('/') is ["", var type, var value, ..] &&
                              type.Equals("subscriptions", StringComparison.OrdinalIgnoreCase) &&
                              Guid.TryParse(value, out var subscription) ? subscription : (Guid?)null)
                .Where(id => id != null).Distinct().Take(2).ToList();
            return ids.Count == 1 ? ids[0] : null;
        }
    }

    /// <summary>Reads the JSON output of the given command.</summary>
    /// <exception cref="InvalidDataException">The text is not the JSON output of that command.</exception>
    public static JsonCostRetriever Parse(string json, string command)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("It is empty. Check that the command that created it did not fail.");

        try
        {
            // PowerShell can add a byte order mark when it pipes text.
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = document.RootElement;

            // An empty list looks the same for every command that returns a list.
            var isEmptyList = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 0;
            var actual = isEmptyList && command != AccumulatedCost ? command : GetCommand(root);
            if (actual != command)
                throw new InvalidDataException(actual != null
                    ? $"It contains the output of {actual}, but the output of {command} is needed. {Hint(command)}"
                    : $"It does not contain the output of {command}. {Hint(command)}");

            var result = new JsonCostRetriever();
            switch (command)
            {
                case AccumulatedCost:
                    result.ReadAccumulatedCost(root.Deserialize<AccumulatedCostFile>(Options)!);
                    break;
                case DailyCosts:
                    var days = root.Deserialize<List<DailyCostFile>>(Options)!;
                    result.Dimension = days.Select(d => d.Dimension).FirstOrDefault(d => d != null);
                    result._dailyCosts = days.SelectMany(d => d.Items.Select(i =>
                        new CostDailyItem(d.Date, i.Name ?? string.Empty, i.Cost, i.CostUsd, i.Currency, i.Tags))).ToList();
                    break;
                case CostByResource:
                    result._resources = root.Deserialize<List<CostResourceItem>>(Options)!.Select(CheckResource).ToList();
                    break;
                case Budgets:
                    result._budgets = root.Deserialize<List<BudgetItem>>(Options)!.Select(NormalizeBudget).ToList();
                    break;
            }

            return result;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"It is not valid JSON, or not the output of {command}: {e.Message} {Hint(command)}", e);
        }
    }

    private static CostResourceItem CheckResource(CostResourceItem resource) => resource with
    {
        ResourceId = resource.ResourceId ?? throw new InvalidDataException("It has a resource without a ResourceId."),
        ResourceType = resource.ResourceType ?? string.Empty,
        ResourceGroupName = resource.ResourceGroupName ?? string.Empty,
        Tags = resource.Tags ?? []
    };

    /// <summary>
    /// Files from earlier versions have null for notifications and contacts that Azure did not return.
    /// They also have dates with an offset, which the deserializer converts to local time.
    /// Budget dates are UTC dates, as local time moves them a day back west of UTC.
    /// </summary>
    internal static BudgetItem NormalizeBudget(BudgetItem budget) => budget with
    {
        Name = budget.Name ?? string.Empty,
        TimeGrain = budget.TimeGrain ?? string.Empty,
        StartDate = ToUtc(budget.StartDate),
        EndDate = ToUtc(budget.EndDate),
        Notifications = (budget.Notifications ?? []).OfType<Notification>().Select(n => n with
        {
            Operator = n.Operator ?? string.Empty,
            ContactEmails = n.ContactEmails ?? [],
            ContactRoles = n.ContactRoles ?? [],
            ContactGroups = n.ContactGroups ?? []
        }).ToList()
    };

    private static DateTime ToUtc(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

    private static string Hint(string command) => $"Create it with `azure-cost {command} -o json`, without --query.";

    /// <summary>Recognizes the command that created the JSON by the properties. Returns null when it is something else.</summary>
    private static string? GetCommand(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            string[] lists = ["cost", "forecastedCosts", "byServiceNames", "ByLocation", "ByResourceGroup"];
            if (lists.All(name => root.TryGetProperty(name, out var list) && IsList(list)))
                // The differences between two periods have the same shape, but do not come from a query.
                return root.TryGetProperty("query", out var query) && query.ValueKind == JsonValueKind.Null ? "diff" : AccumulatedCost;
            if (root.TryGetProperty("SubCommand", out _))
                return "threshold";
            if (root.TryGetProperty("PerTagCoverage", out _))
                return "allocationCoverage";
            return root.EnumerateObject().Any() && root.EnumerateObject().All(tag =>
                tag.Value.ValueKind == JsonValueKind.Object && tag.Value.EnumerateObject().All(value => IsList(value.Value)))
                ? "costByTag"
                : null;
        }

        if (!IsList(root) || root.GetArrayLength() == 0)
            return null;

        bool Has(string name) => root.EnumerateArray().All(item => item.TryGetProperty(name, out _));

        if (root.EnumerateArray().All(item => item.TryGetProperty("Items", out var items) && IsList(items)))
            return DailyCosts;
        if (Has("AnomalyType"))
            return "detectAnomalies";
        if (Has("ResourceId") && Has("Meter"))
            return CostByResource;
        return Has("TimeGrain") ? Budgets : null;

        static bool IsList(JsonElement element) => element.ValueKind == JsonValueKind.Array &&
                                                   element.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object);
    }

    private void ReadAccumulatedCost(AccumulatedCostFile file)
    {
        Query = file.Query;
        var subscription = new Subscription(string.Empty, string.Empty, [], file.Subscription?.SubscriptionId ?? string.Empty,
            string.Empty, file.Subscription?.DisplayName ?? "unknown subscription", string.Empty,
            new SubscriptionPolicies(string.Empty, string.Empty, string.Empty));

        var lacksUsd = ForecastLacksUsdIn(file);
        var forecast = file.ForecastedCosts
            .Select(c => new CostItem(c.Date, c.Cost, lacksUsd ? 0 : c.CostUsd!.Value, c.Currency)).ToList();

        _accumulatedCost = new AccumulatedCostDetails(subscription, null, file.Cost, forecast,
            ToItems(file.ByServiceNames, c => c.ServiceName),
            ToItems(file.ByLocation, c => c.Location),
            ToItems(file.ByResourceGroup, c => c.ResourceGroup),
            file.BySubscription == null ? null : ToItems(file.BySubscription, c => c.Subscription)) { Budgets = file.Budgets?.Select(NormalizeBudget).ToList(), AnchorDate = file.Totals?.AnchorDate, ForecastLacksUsd = lacksUsd };

        static List<CostNamedItem> ToItems(List<NamedCost> costs, Func<NamedCost, string?> getName) =>
            costs.Select(c => new CostNamedItem(getName(c) ?? string.Empty, c.Cost, c.CostUsd, c.Currency)).ToList();
    }

    /// <summary>
    /// Earlier versions wrote the forecast in the billing currency as CostUsd as well. Those files do not have
    /// forecastHasCostUsd, and the same amount twice for every cost that is not in dollars.
    /// </summary>
    private static bool ForecastLacksUsdIn(AccumulatedCostFile file)
    {
        if (file.ForecastHasCostUsd == false || file.ForecastedCosts.Any(c => c.CostUsd == null))
            return true;
        if (file.ForecastHasCostUsd == true)
            return false;

        var others = file.ForecastedCosts.Where(c => c.Cost != 0 && !UsdCosts.IsUsd(c.Currency)).ToList();
        return others.Count > 0 && others.All(c => c.CostUsd == c.Cost);
    }

    // The options for the query have no effect here. They are rejected before, see OfflineData.

    public Task<Subscription> RetrieveSubscription(bool includeDebugOutput, Guid subscriptionId) =>
        Task.FromResult(Accumulated.Subscription!);

    public Task<IEnumerable<CostItem>> RetrieveCosts(bool includeDebugOutput, Scope scope, string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult(Accumulated.Costs);

    public Task<IEnumerable<CostItem>> RetrieveForecastedCosts(bool includeDebugOutput, Scope scope, string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult(Accumulated.ForecastedCosts);

    public bool ForecastLacksUsd => Accumulated.ForecastLacksUsd;

    public Task<IEnumerable<CostNamedItem>> RetrieveCostByServiceName(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult(Accumulated.ByServiceNameCosts);

    public Task<IEnumerable<CostNamedItem>> RetrieveCostByLocation(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult(Accumulated.ByLocationCosts);

    public Task<IEnumerable<CostNamedItem>> RetrieveCostByResourceGroup(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult(Accumulated.ByResourceGroupCosts);

    public Task<IEnumerable<CostNamedItem>> RetrieveCostBySubscription(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) => Task.FromResult(Accumulated.BySubscriptionCosts ?? []);

    public Task<IEnumerable<CostResourceItem>> RetrieveCostForResources(bool settingsDebug, Scope scope, string[] filter,
        MetricType metric, bool excludeMeterDetails, TimeframeType settingsTimeframe, DateOnly from, DateOnly to) =>
        Task.FromResult<IEnumerable<CostResourceItem>>(excludeMeterDetails
            ? CostResourceAggregator.AggregateByResource(_resources)
            : _resources);

    public Task<IEnumerable<BudgetItem>> RetrieveBudgets(bool settingsDebug, Scope scope) =>
        Task.FromResult<IEnumerable<BudgetItem>>(_accumulatedCost == null
            ? _budgets
            : _accumulatedCost.Budgets ?? throw new InvalidOperationException("The input has no budgets."));

    public Task<IEnumerable<CostDailyItem>> RetrieveDailyCost(bool settingsDebug, Scope scope, string[] filter, MetricType metric,
        string dimension, TimeframeType settingsTimeframe, DateOnly settingsFrom, DateOnly settingsTo, bool includeTags)
    {
        // With tags, there is a row for each combination of tags. Merge these when the tags are not needed.
        IEnumerable<CostDailyItem> costs = includeTags || !HasTags
            ? _dailyCosts
            : _dailyCosts.GroupBy(c => (c.Date, c.Name, c.Currency))
                .Select(g => new CostDailyItem(g.Key.Date, g.Key.Name, g.Sum(c => c.Cost), g.Sum(c => c.CostUsd), g.Key.Currency, null))
                .ToList();
        return Task.FromResult(costs);
    }

    public Task<IEnumerable<UsageDetails>> RetrieveUsageDetails(bool includeDebugOutput, Scope scope, string filter,
        DateOnly from, DateOnly to) => throw new NotSupportedException("Usage details cannot be read from a file.");

    internal AccumulatedCostDetails Accumulated =>
        _accumulatedCost ?? throw new InvalidOperationException("The input has no accumulated costs.");

    /// <summary>The options that decided which costs are in the output. The formatters need some of these as well.</summary>
    internal record CostQuery(TimeframeType Timeframe, MetricType Metric, Guid? Subscription = null, string? ResourceGroup = null,
        string? BillingAccount = null, string? EnrollmentAccount = null, DateOnly? From = null, DateOnly? To = null, string[]? Filter = null);

    // The shape of the JSON files. Parameters with a default value are missing in files of older versions.
    private record AccumulatedCostFile(List<CostItem> Cost, List<ForecastedCost> ForecastedCosts, List<NamedCost> ByServiceNames,
        List<NamedCost> ByLocation, List<NamedCost> ByResourceGroup, List<NamedCost>? BySubscription = null,
        SubscriptionName? Subscription = null, CostQuery? Query = null, List<BudgetItem>? Budgets = null,
        FileTotals? Totals = null, bool? ForecastHasCostUsd = null);
    private record ForecastedCost(DateOnly Date, double Cost, double? CostUsd, string Currency);
    private record FileTotals(DateOnly? AnchorDate = null);
    private record NamedCost(double Cost, double CostUsd, string Currency, string? ServiceName = null, string? Location = null,
        string? ResourceGroup = null, string? Subscription = null);
    private record SubscriptionName(string SubscriptionId, string DisplayName);
    private record DailyCostFile(DateOnly Date, List<DailyCostItem> Items, string? Dimension = null);
    private record DailyCostItem(string Name, double Cost, double CostUsd, string Currency, Dictionary<string, string>? Tags = null);
}
