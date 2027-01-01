namespace AzureCostCli.CostApi;

/// <summary>
/// Merges cost rows per resource. Used for <c>--exclude-meter-details</c> (Azure, <c>--input</c> and <c>--demo</c>) and by costByTag,
/// so all of them show the same lines.
/// </summary>
public static class CostResourceAggregator
{
    /// <summary>
    /// Merges the rows of each resource into one item per currency. Resource IDs are compared without regard to case, as Azure
    /// returns the same ID in different cases. The costs are summed and the locations combined (a resource can have
    /// rows in West Europe and Intercontinental, which becomes "West Europe, Intercontinental"). The meter details are removed.
    /// Only the tags that are equal on all rows are kept, so an item never shows a tag that holds for part of its cost.
    /// Rows without costs or without a currency are added to the row of the (first) currency with costs.
    /// Rows without a resource ID become one item (per currency) as well. The order is that of the first row of each resource.
    /// </summary>
    public static List<CostResourceItem> AggregateByResource(IEnumerable<CostResourceItem> rows) =>
        rows.GroupBy(row => row.ResourceId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .SelectMany(SplitByCurrency)
            .Select(group =>
            {
                var items = group.ToList();
                return items[0] with
                {
                    Cost = items.Sum(row => row.Cost),
                    CostUSD = items.Sum(row => row.CostUSD),
                    ResourceId = items[0].ResourceId ?? string.Empty,
                    Currency = group.Key,
                    ResourceLocation = string.Join(", ",
                        items.Select(row => row.ResourceLocation).Distinct(StringComparer.OrdinalIgnoreCase)),
                    ServiceName = null,
                    ServiceTier = null,
                    Meter = null,
                    Tags = GetCommonTags(items)
                };
            })
            .ToList();

    private static IEnumerable<IGrouping<string, CostResourceItem>> SplitByCurrency(IEnumerable<CostResourceItem> resource)
    {
        var rows = resource.ToList();
        var currencies = rows.Where(row => !string.IsNullOrWhiteSpace(row.Currency) && (row.Cost != 0 || row.CostUSD != 0))
            .Select(row => row.Currency).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        return rows.GroupBy(row => currencies.Find(c => c.Equals(row.Currency, StringComparison.OrdinalIgnoreCase))
                                   ?? currencies.FirstOrDefault() ?? row.Currency, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the tags that all rows share (keys and values compared without regard to case), with the key as on the first row.
    /// The time is linear in rows x tags.
    /// </summary>
    public static Dictionary<string, string> GetCommonTags(IReadOnlyList<CostResourceItem> rows)
    {
        if (rows.Count == 0)
            return [];

        // Tags are never null from the API; a file can still have null, which counts as no tags.
        // When keys only differ in case, the first one counts, as in costByTag.
        var common = new Dictionary<string, string>(ToLookup(rows[0].Tags));
        foreach (var row in rows.Skip(1))
        {
            if (common.Count == 0)
                break;

            var lookup = ToLookup(row.Tags);
            foreach (var tag in common.ToList())
            {
                if (!lookup.TryGetValue(tag.Key, out var value) || !string.Equals(value, tag.Value, StringComparison.OrdinalIgnoreCase))
                    common.Remove(tag.Key);
            }
        }

        return common;
    }

    private static Dictionary<string, string> ToLookup(Dictionary<string, string>? tags)
    {
        if (tags == null)
            return new Dictionary<string, string>();
        if (tags.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
            return tags;

        // The first tag wins when keys only differ in case.
        var lookup = new Dictionary<string, string>(tags.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
            lookup.TryAdd(tag.Key, tag.Value);
        return lookup;
    }
}
