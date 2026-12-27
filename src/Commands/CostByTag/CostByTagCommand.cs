using AzureCostCli.CostApi;
using AzureCostCli.OutputFormatters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace AzureCostCli.Commands.CostByTag;

public class CostByTagCommand : AsyncCommand<CostByTagSettings>
{
    private ICostRetriever _costRetriever;
    private readonly Dictionary<OutputFormat, BaseOutputFormatter> _outputFormatters = OutputFormatterFactory.Create();

    public CostByTagCommand(ICostRetriever costRetriever)
    {
        _costRetriever = costRetriever;
    }

    public override ValidationResult Validate(CommandContext context, CostByTagSettings settings)
    {
        var subResult = OfflineData.ValidateSource(context, settings, ref _costRetriever);
        if (!subResult.Successful) return subResult;

        return CommandHelpers.ValidateTimeframe(settings);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, CostByTagSettings settings, CancellationToken cancellationToken)
    {
        CommandHelpers.PrintVersionIfDebug(settings.Debug);

        _costRetriever.CostApiAddress = settings.CostApiAddress;
        _costRetriever.HttpTimeout = TimeSpan.FromSeconds(settings.HttpTimeout);

        IEnumerable<CostResourceItem> resources = Enumerable.Empty<CostResourceItem>();

        await AnsiConsoleExt.StatusAsync(settings.Quiet, "Fetching cost data for resources...", async ctx =>
            {
                resources = await _costRetriever.RetrieveCostForResources(
                    settings.Debug,
                    settings.GetScope, settings.Filter,
                    settings.Metric,
                    // Without meter details, the retriever merges all rows of a resource and keeps only the
                    // tags of the first one. We need the tags of each row, so aggregate here instead.
                    excludeMeterDetails: false,
                    settings.Timeframe,
                    settings.GetFromDate(),
                    settings.GetToDate());
            });

        var byTags = GetResourcesByTag(resources, settings.IncludeUntagged, settings.Tags.ToArray());

        // Write the output
        await _outputFormatters[settings.Output]
            .WriteCostByTag(settings, byTags);

        // Count every cost once, also when it is listed below more than one tag
        var shown = resources.Where(r => settings.IncludeUntagged || settings.Tags.Any(tag => GetTagValue(r, tag) != null)).ToList();
        return CommandHelpers.CheckCostThreshold(shown.Sum(r => settings.UseUSD ? r.CostUSD : r.Cost), settings.FailIfOver,
            settings.UseUSD ? "USD" : shown.FirstOrDefault()?.Currency ?? "USD");
    }

    /// <summary>
    /// Groups the cost rows by tag key and tag value. The cost of each row goes to the tag value on that row,
    /// as the tags of a resource can change during the period. Within a tag value, each resource is listed once.
    /// </summary>
    public static Dictionary<string, Dictionary<string, List<CostResourceItem>>> GetResourcesByTag(
        IEnumerable<CostResourceItem> resources, bool includeUntagged, params string[] tags)
    {
        const string untaggedGroup = "(untagged)";

        var rows = resources.ToList();
        var resourcesByTag =
            new Dictionary<string, Dictionary<string, List<CostResourceItem>>>(StringComparer.OrdinalIgnoreCase);

        foreach (var tag in tags.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            resourcesByTag[tag] = rows
                .Select(row => (Row: row, Value: GetTagValue(row, tag)))
                .Where(x => includeUntagged || x.Value != null)
                .GroupBy(x => x.Value ?? untaggedGroup, x => x.Row, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, AggregateByResource, StringComparer.OrdinalIgnoreCase);
        }

        return resourcesByTag;
    }

    private static string? GetTagValue(CostResourceItem row, string tag) =>
        row.Tags?.FirstOrDefault(t => string.Equals(t.Key, tag, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>
    /// Merges the rows of each resource into one item. Rows without a resource ID become one item as well.
    /// </summary>
    private static List<CostResourceItem> AggregateByResource(IEnumerable<CostResourceItem> rows) =>
        rows.GroupBy(row => row.ResourceId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First() with
            {
                Cost = group.Sum(row => row.Cost),
                CostUSD = group.Sum(row => row.CostUSD),
                ResourceId = group.Key,
                ResourceLocation = string.Join(", ",
                    group.Select(row => row.ResourceLocation).Distinct(StringComparer.OrdinalIgnoreCase)),
                ServiceName = null,
                ServiceTier = null,
                Meter = null,
                Tags = GetCommonTags(group)
            })
            .ToList();

    /// <summary>
    /// Returns the tags that all rows share, so an item never shows a tag that only holds for part of its cost.
    /// </summary>
    private static Dictionary<string, string> GetCommonTags(IEnumerable<CostResourceItem> rows)
    {
        var items = rows.ToList();

        return (items[0].Tags ?? [])
            .Where(tag => items.All(row =>
                string.Equals(GetTagValue(row, tag.Key), tag.Value, StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(tag => tag.Key, tag => tag.Value);
    }
}