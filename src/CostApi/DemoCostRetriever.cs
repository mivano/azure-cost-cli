using AzureCostCli.Commands;

namespace AzureCostCli.CostApi;

/// <summary>
/// Returns invented costs, used by --demo. Never calls Azure. All results are totals of the same daily costs per meter,
/// so they match between commands. The costs only depend on the date, and are the same for every run on that day.
/// </summary>
public sealed class DemoCostRetriever(DateOnly today) : ICostRetriever
{
    public static readonly Guid SubscriptionId = new("11111111-2222-3333-4444-555555555555");

    private const string Currency = "EUR";
    private const double UsdRate = 1.17;
    private const string Prefix = $"/subscriptions/11111111-2222-3333-4444-555555555555";

    /// <summary>How the costs of a meter change over time, next to the difference between weekdays and weekends.</summary>
    private enum Trend { Steady, Growing, Spike, New, Removed }

    private const int SpikeDaysAgo = 5, NewDaysAgo = 9, RemovedDaysAgo = 8;

    /// <param name="PerDay">The costs on a weekday.</param>
    /// <param name="Weekend">The part of the costs that remains in the weekend.</param>
    private record DemoMeter(string Resource, string Type, string Group, string Location, string Service, string Tier, string Name,
        double PerDay, double Weekend = 1, Trend Trend = Trend.Steady)
    {
        public string Id => $"{Prefix}/resourceGroups/{Group}/providers/{Type}/{Resource}";
    }

    private const string Shop = "rg-webshop-prod", ShopTest = "rg-webshop-test", Data = "rg-data-prod", Platform = "rg-platform-prod",
        Monitoring = "rg-monitoring", Ai = "rg-ai-poc", Legacy = "rg-legacy-reports";
    private const string West = "West Europe", North = "North Europe", Sweden = "Sweden Central";

    private static readonly DemoMeter[] Meters =
    [
        new("asp-webshop-prod", "microsoft.web/serverfarms", Shop, West, "Azure App Service", "Premium v3 Plan", "P1 v3 App", 14.20),
        new("sqldb-webshop-prod", "microsoft.sql/servers/databases", Shop, West, "SQL Database", "General Purpose", "vCore", 18.40),
        new("sqldb-webshop-prod", "microsoft.sql/servers/databases", Shop, West, "SQL Database", "General Purpose Storage", "Data Stored", 2.10),
        new("redis-webshop-prod", "microsoft.cache/redis", Shop, West, "Azure Cache for Redis", "Standard", "C2 Cache", 5.60),
        new("afd-webshop-prod", "microsoft.cdn/profiles", Shop, "Global", "Azure Front Door Service", "Standard", "Data Transfer Out", 6.80, 1.30),
        new("stwebshopprod", "microsoft.storage/storageaccounts", Shop, West, "Storage", "Hot LRS", "Data Stored", 3.20),
        new("stwebshopprod", "microsoft.storage/storageaccounts", Shop, West, "Storage", "Hot LRS", "Write Operations", 0.90, 0.60),
        new("kv-webshop-prod", "microsoft.keyvault/vaults", Shop, West, "Key Vault", "Standard", "Operations", 0.25, 0.70),

        new("asp-webshop-test", "microsoft.web/serverfarms", ShopTest, West, "Azure App Service", "Basic Plan", "B2 App", 3.90),
        new("sqldb-webshop-test", "microsoft.sql/servers/databases", ShopTest, West, "SQL Database", "General Purpose", "vCore", 3.10, 0.20),
        new("vm-webshop-test", "microsoft.compute/virtualmachines", ShopTest, West, "Virtual Machines", "Dv5 Series", "D2s v5", 4.80, 0.10),

        new("dbw-sales-prod", "microsoft.databricks/workspaces", Data, North, "Azure Databricks", "Premium", "Jobs Compute DBU", 16.50, 0.35, Trend.Spike),
        new("adf-sales-prod", "microsoft.datafactory/factories", Data, North, "Azure Data Factory v2", "Standard", "Data Movement", 7.40, 0.40),
        new("stsaleslake", "microsoft.storage/storageaccounts", Data, North, "Storage", "Data Lake Storage Gen2", "Hot LRS Data Stored", 8.70),

        new("aks-platform-prod", "microsoft.containerservice/managedclusters", Platform, West, "Virtual Machines", "Dv5 Series", "D4s v5", 24.60, 0.80),
        new("aks-platform-prod", "microsoft.containerservice/managedclusters", Platform, West, "Azure Kubernetes Service", "Standard", "Uptime SLA", 2.20),
        new("disk-platform-prod", "microsoft.compute/disks", Platform, West, "Storage", "Premium SSD", "P20 LRS Disk", 4.40),
        new("acrplatform", "microsoft.containerregistry/registries", Platform, West, "Container Registry", "Standard", "Registry Unit", 0.60),
        new("lb-platform-prod", "microsoft.network/loadbalancers", Platform, West, "Load Balancer", "Standard", "Data Processed", 0.80, 0.75),

        new("log-platform-prod", "microsoft.operationalinsights/workspaces", Monitoring, West, "Log Analytics", "Pay-as-you-go", "Data Ingestion", 15.50, Trend: Trend.Growing),
        new("appi-webshop-prod", "microsoft.insights/components", Monitoring, West, "Azure Monitor", "Application Insights", "Data Ingestion", 2.40, Trend: Trend.Growing),

        new("oai-chatbot-poc", "microsoft.cognitiveservices/accounts", Ai, Sweden, "Azure OpenAI", "GPT", "Output Tokens", 13.80, Trend: Trend.New),
        new("srch-chatbot-poc", "microsoft.search/searchservices", Ai, Sweden, "Azure AI Search", "Basic", "Search Unit", 2.60, Trend: Trend.New),

        new("vm-reports-01", "microsoft.compute/virtualmachines", Legacy, North, "Virtual Machines", "Ev3 Series", "E2 v3", 6.70, Trend: Trend.Removed),
        new("disk-reports-01", "microsoft.compute/disks", Legacy, North, "Storage", "Standard HDD", "S30 LRS Disk", 1.30, Trend: Trend.Removed)
    ];

    // The resource group rg-legacy-reports has no tags.
    private static readonly Dictionary<string, string> NoTags = [];
    private static readonly Dictionary<string, Dictionary<string, string>> Tags = new()
    {
        [Shop] = new() { ["environment"] = "prod", ["cost-center"] = "webshop", ["owner"] = "team-shop" },
        [ShopTest] = new() { ["environment"] = "test", ["cost-center"] = "webshop", ["owner"] = "team-shop" },
        [Data] = new() { ["environment"] = "prod", ["cost-center"] = "data", ["owner"] = "team-data" },
        [Platform] = new() { ["environment"] = "prod", ["cost-center"] = "platform", ["owner"] = "team-platform" },
        [Monitoring] = new() { ["environment"] = "prod", ["cost-center"] = "platform", ["owner"] = "team-platform" },
        [Ai] = new() { ["environment"] = "dev", ["cost-center"] = "innovation", ["owner"] = "team-data" }
    };

    private static readonly Dictionary<string, Func<DemoMeter, string>> Dimensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ResourceGroupName"] = m => m.Group,
        ["ResourceGroup"] = m => m.Group,
        ["ResourceId"] = m => m.Id,
        ["ResourceType"] = m => m.Type,
        ["ResourceLocation"] = m => m.Location,
        ["ServiceName"] = m => m.Service,
        ["ServiceTier"] = m => m.Tier,
        ["MeterCategory"] = m => m.Service,
        ["MeterSubCategory"] = m => m.Tier,
        ["Meter"] = m => m.Name,
        ["ChargeType"] = _ => "Usage",
        ["PublisherType"] = _ => "Microsoft"
    };

    public static IEnumerable<string> DimensionNames => Dimensions.Keys;

    public string CostApiAddress { get; set; } = string.Empty;
    public TimeSpan HttpTimeout { get; set; }

    public Task<Subscription> RetrieveSubscription(bool includeDebugOutput, Guid subscriptionId) => Task.FromResult(
        new Subscription(Prefix, string.Empty, [], SubscriptionId.ToString(), string.Empty, "Contoso Demo", "Enabled",
            new SubscriptionPolicies(string.Empty, string.Empty, string.Empty)));

    public Task<IEnumerable<CostItem>> RetrieveCosts(bool includeDebugOutput, Scope scope, string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        Task.FromResult(SumPerDay(GetCosts(filter, ResolveTimeframe(timeFrame, from, to))));

    public Task<IEnumerable<CostItem>> RetrieveForecastedCosts(bool includeDebugOutput, Scope scope, string[] filter, MetricType metric,
        TimeframeType timeFrame, DateOnly from, DateOnly to)
    {
        var (start, end) = timeFrame == TimeframeType.Custom ? (from, to) : ResolveTimeframe(timeFrame, from, to);
        return Task.FromResult(SumPerDay(GetCosts(filter, (start, end), isForecast: true)));
    }

    public Task<IEnumerable<CostNamedItem>> RetrieveCostByServiceName(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        Task.FromResult(SumBy(m => m.Service, filter, timeFrame, from, to));

    public Task<IEnumerable<CostNamedItem>> RetrieveCostByLocation(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        Task.FromResult(SumBy(m => m.Location, filter, timeFrame, from, to));

    public Task<IEnumerable<CostNamedItem>> RetrieveCostByResourceGroup(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        Task.FromResult(SumBy(m => m.Group, filter, timeFrame, from, to));

    public Task<IEnumerable<CostNamedItem>> RetrieveCostBySubscription(bool includeDebugOutput, Scope scope, string[] filter,
        MetricType metric, TimeframeType timeFrame, DateOnly from, DateOnly to) =>
        Task.FromResult(SumBy(_ => "Contoso Demo", filter, timeFrame, from, to));

    public Task<IEnumerable<CostResourceItem>> RetrieveCostForResources(bool settingsDebug, Scope scope, string[] filter,
        MetricType metric, bool excludeMeterDetails, TimeframeType settingsTimeframe, DateOnly from, DateOnly to)
    {
        var items = GetCosts(filter, ResolveTimeframe(settingsTimeframe, from, to))
            .GroupBy(c => c.Meter)
            .Select(g => (Meter: g.Key, Cost: Sum(g), Usd: SumUsd(g)))
            .Where(c => c.Cost > 0)
            .Select(c => new CostResourceItem(c.Cost, c.Usd, c.Meter.Id, c.Meter.Type, c.Meter.Location, "Usage", c.Meter.Group,
                "Microsoft", c.Meter.Service, c.Meter.Tier, c.Meter.Name, GetTags(c.Meter), Currency))
            .ToList();
        return Task.FromResult<IEnumerable<CostResourceItem>>(
            excludeMeterDetails ? CostResourceAggregator.AggregateByResource(items) : items);
    }

    public Task<IEnumerable<CostDailyItem>> RetrieveDailyCost(bool settingsDebug, Scope scope, string[] filter, MetricType metric,
        string dimension, TimeframeType settingsTimeframe, DateOnly settingsFrom, DateOnly settingsTo, bool includeTags)
    {
        var getName = Dimensions[dimension];
        var costs = GetCosts(filter, ResolveTimeframe(settingsTimeframe, settingsFrom, settingsTo));

        // Keep the days without costs of an item that has costs on other days: detectAnomalies needs these.
        return Task.FromResult<IEnumerable<CostDailyItem>>(costs
            .GroupBy(c => (Name: getName(c.Meter), Tags: includeTags ? GetTags(c.Meter) : null))
            .Where(g => Sum(g) > 0)
            .SelectMany(g => g.GroupBy(c => c.Date)
                .Select(day => new CostDailyItem(day.Key, g.Key.Name, Sum(day), SumUsd(day), Currency, g.Key.Tags)))
            .OrderBy(c => c.Date)
            .ToList());
    }

    public Task<IEnumerable<BudgetItem>> RetrieveBudgets(bool settingsDebug, Scope scope)
    {
        var month = new DateOnly(today.Year, today.Month, 1);

        // The amounts follow from the costs, so there is one budget of each status on every day of the month.
        return Task.FromResult<IEnumerable<BudgetItem>>(
        [
            Create("contoso-monthly", "Monthly", month, 1, null, (_, forecast) => Math.Ceiling(forecast * 1.35 / 100) * 100) with
            {
                StartDate = ToDateTime(new DateOnly(today.Year - 1, 1, 1))
            },
            Create("data-yearly", "Annually", month.AddMonths(-8), 12, Data, (spend, _) => Math.Round(spend / 0.88 / 50) * 50),
            Create("monitoring-quarterly", "Quarterly", month.AddMonths(-2), 3, Monitoring, (spend, _) => Math.Floor(spend / 1.08 / 10) * 10)
        ]);

        BudgetItem Create(string name, string timeGrain, DateOnly start, int months, string? group, Func<double, double, double> getAmount)
        {
            string[] filter = group == null ? [] : [$"ResourceGroupName={group}"];
            var spend = Sum(GetCosts(filter, (start, today)));
            var forecast = Math.Round(spend + Sum(GetCosts(filter, (today.AddDays(1), start.AddMonths(months).AddDays(-1)), isForecast: true)), 2);
            return new BudgetItem(name, $"{Prefix}/providers/Microsoft.Consumption/budgets/{name}", getAmount(spend, forecast), timeGrain,
                ToDateTime(start), ToDateTime(new DateOnly(today.Year + 5, 12, 31)), Math.Round(spend, 2), Currency, forecast, Currency,
                [
                    new Notification("Actual_GreaterThan_80_Percent", true, "GreaterThan", 80, ["finops@example.com"], ["Owner"], []),
                    new Notification("Forecasted_GreaterThan_100_Percent", true, "GreaterThan", 100, ["finops@example.com"], [], [])
                ]) { HasFilter = group != null };
        }

        static DateTime ToDateTime(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    }

    public Task<IEnumerable<UsageDetails>> RetrieveUsageDetails(bool includeDebugOutput, Scope scope, string filter,
        DateOnly from, DateOnly to) => throw new NotSupportedException("There are no usage details in the demo data.");

    private (DateOnly From, DateOnly To) ResolveTimeframe(TimeframeType timeframe, DateOnly from, DateOnly to)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        return timeframe switch
        {
            TimeframeType.Custom => (from, to < today ? to : today),
            TimeframeType.TheLastMonth or TimeframeType.TheLastBillingMonth => (month.AddMonths(-1), month.AddDays(-1)),
            TimeframeType.WeekToDate => (today.AddDays(-(int)today.DayOfWeek), today),
            _ => (month, today)
        };
    }

    /// <summary>Returns the costs of each meter on each day, including days on which these are zero.</summary>
    private List<(DemoMeter Meter, DateOnly Date, double Cost)> GetCosts(string[] filter, (DateOnly From, DateOnly To) period,
        bool isForecast = false)
    {
        var meters = Meters.Where(m => filter.All(f => Matches(m, f))).ToList();
        return Enumerable.Range(0, Math.Max(0, period.To.DayNumber - period.From.DayNumber + 1))
            .Select(period.From.AddDays)
            .SelectMany(date => meters.Select(meter => (meter, date, GetCost(meter, date, isForecast))))
            .ToList();
    }

    /// <summary>Checks a filter such as ResourceGroupName=a;b. Other names than those of the dimensions are tags, just as for Azure.</summary>
    private static bool Matches(DemoMeter meter, string filter)
    {
        var parts = filter.Split('=', 2);
        var value = Dimensions.TryGetValue(parts[0], out var getValue) ? getValue(meter) : GetTags(meter).GetValueOrDefault(parts[0]);
        return parts[1].Split(';').Contains(value, StringComparer.OrdinalIgnoreCase);
    }

    private double GetCost(DemoMeter meter, DateOnly date, bool isForecast)
    {
        var daysAgo = today.DayNumber - date.DayNumber;
        var cost = meter.PerDay * (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? meter.Weekend : 1);

        switch (meter.Trend)
        {
            // These rise every day, so without the variation below.
            case Trend.Growing:
                return Math.Round(cost * Math.Max(0.2, 1 - 0.013 * daysAgo), 4);
            case Trend.New:
                return daysAgo > NewDaysAgo ? 0 : Math.Round(cost * (1 - 0.06 * Math.Max(0, daysAgo)), 4);
            case Trend.Removed when daysAgo < RemovedDaysAgo:
                return 0;
        }

        if (!isForecast)
        {
            cost *= 1 + 0.05 * GetVariation(meter, date);
            if (meter.Trend == Trend.Spike && daysAgo == SpikeDaysAgo)
                cost += meter.PerDay * 3;
        }

        return Math.Round(cost, 4);
    }

    /// <summary>Returns a value from -1 to 1. Does not use GetHashCode, as that differs between runs.</summary>
    private static double GetVariation(DemoMeter meter, DateOnly date)
    {
        var hash = 2166136261u;
        foreach (var c in $"{meter.Resource}{meter.Name}{date.DayNumber}")
            hash = unchecked((hash ^ c) * 16777619u);
        return hash % 2001 / 1000.0 - 1;
    }

    private static Dictionary<string, string> GetTags(DemoMeter meter) => Tags.GetValueOrDefault(meter.Group, NoTags);

    private static IEnumerable<CostItem> SumPerDay(List<(DemoMeter Meter, DateOnly Date, double Cost)> costs) =>
        costs.GroupBy(c => c.Date).Select(g => new CostItem(g.Key, Sum(g), SumUsd(g), Currency)).ToList();

    private IEnumerable<CostNamedItem> SumBy(Func<DemoMeter, string> getName, string[] filter, TimeframeType timeframe, DateOnly from, DateOnly to) =>
        GetCosts(filter, ResolveTimeframe(timeframe, from, to)).GroupBy(c => getName(c.Meter))
            .Select(g => new CostNamedItem(g.Key, Sum(g), SumUsd(g), Currency))
            .Where(c => c.Cost > 0)
            .ToList();

    // Round the sums, as adding floating point numbers gives values such as 0.30000000000000004.
    private static double Sum(IEnumerable<(DemoMeter Meter, DateOnly Date, double Cost)> costs) => Math.Round(costs.Sum(c => c.Cost), 4);
    private static double SumUsd(IEnumerable<(DemoMeter Meter, DateOnly Date, double Cost)> costs) => Math.Round(Sum(costs) * UsdRate, 4);
}
