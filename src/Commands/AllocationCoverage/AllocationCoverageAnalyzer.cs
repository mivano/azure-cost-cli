using System.Globalization;
using AzureCostCli.CostApi;

namespace AzureCostCli.Commands.AllocationCoverage;

/// <summary>
/// Evaluates dollar-weighted tag allocation coverage across Azure Cost Management resource rows.
/// Uses gross positive billed spend as the coverage denominator so credits and refunds cannot
/// mask untagged spend, honors inherited tags on empty-ResourceId charges while separating
/// unallocated non-resource charges as unattributed spend, and fails closed
/// (<see cref="AllocationCoverageStatus.NoData"/> with null percentages) when no positive billed
/// spend exists.
/// </summary>
public static class AllocationCoverageAnalyzer
{
    public static AllocationCoverageResult Analyze(
        IEnumerable<CostResourceItem> resources,
        AllocationCoverageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(settings);

        return Analyze(
            resources,
            settings.Tags,
            settings.UseUSD,
            settings.MinCoverage,
            settings.Top);
    }

    public static AllocationCoverageResult Analyze(
        IEnumerable<CostResourceItem> resources,
        IReadOnlyCollection<string> requiredTags,
        bool useUsd = false,
        double? minCoveragePercent = null,
        int top = 10)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(requiredTags);

        var normalizedTags = NormalizeTags(requiredTags);
        if (normalizedTags.Length == 0)
            throw new ArgumentException("At least one non-empty required tag key must be provided.", nameof(requiredTags));

        if (minCoveragePercent.HasValue && (!double.IsFinite(minCoveragePercent.Value)
                                            || minCoveragePercent.Value < 0
                                            || minCoveragePercent.Value > 100))
            throw new ArgumentOutOfRangeException(nameof(minCoveragePercent), "Minimum coverage percentage must be between 0 and 100.");

        if (top < 0)
            throw new ArgumentOutOfRangeException(nameof(top), "Top must be 0 or greater.");

        var items = resources as IList<CostResourceItem> ?? resources.ToList();
        var currency = useUsd
            ? "USD"
            : items.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Currency))?.Currency ?? "USD";

        double totalBilledCost = 0;
        double taggedCost = 0;
        double untaggedCost = 0;
        double unattributedCost = 0;
        double creditOrAdjustmentCost = 0;
        int zeroCostRowCount = 0;
        int creditRowCount = 0;
        int unattributedRowCount = 0;

        var perTagTagged = new double[normalizedTags.Length];
        var perTagUntagged = new double[normalizedTags.Length];
        var perTagUnattributed = new double[normalizedTags.Length];
        var perTagUntaggedResources = Enumerable.Range(0, normalizedTags.Length)
            .Select(_ => new HashSet<string>(StringComparer.OrdinalIgnoreCase))
            .ToArray();

        var untaggedByResource = new Dictionary<string, UntaggedAccumulator>(StringComparer.OrdinalIgnoreCase);
        var unattributedByGroup = new Dictionary<(string ChargeType, string PublisherType), UnattributedAccumulator>();

        foreach (var item in items)
        {
            var cost = useUsd ? item.CostUSD : item.Cost;
            if (!double.IsFinite(cost))
                throw new InvalidDataException($"Non-finite cost value encountered for resource '{item.ResourceId}'.");

            if (cost < 0)
            {
                creditOrAdjustmentCost += cost;
                creditRowCount++;
                continue;
            }

            if (cost == 0)
            {
                zeroCostRowCount++;
                continue;
            }

            totalBilledCost += cost;

            // Cost Management returns an empty ResourceId for charges not tied to an ARM resource
            // (for example, tax, rounding, support, or subscription/billing-level marketplace fees).
            // When tag inheritance is enabled, those rows may still carry required tags; only rows
            // missing required tags without a ResourceId are counted as unattributed spend.
            var hasResourceId = !string.IsNullOrWhiteSpace(item.ResourceId);
            var presentTags = GetNonEmptyTagKeys(item.Tags);
            List<string>? missingTags = null;

            for (var i = 0; i < normalizedTags.Length; i++)
            {
                var requiredTag = normalizedTags[i];
                if (presentTags.Contains(requiredTag))
                {
                    perTagTagged[i] += cost;
                }
                else
                {
                    missingTags ??= new List<string>();
                    missingTags.Add(requiredTag);
                    if (hasResourceId)
                    {
                        perTagUntagged[i] += cost;
                        perTagUntaggedResources[i].Add(item.ResourceId);
                    }
                    else
                    {
                        perTagUnattributed[i] += cost;
                    }
                }
            }

            if (missingTags == null)
            {
                taggedCost += cost;
            }
            else if (hasResourceId)
            {
                untaggedCost += cost;
                if (!untaggedByResource.TryGetValue(item.ResourceId, out var acc))
                {
                    acc = new UntaggedAccumulator(item.ResourceId, item.ResourceGroupName, item.ResourceType, currency);
                    untaggedByResource[item.ResourceId] = acc;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(acc.ResourceGroupName) && !string.IsNullOrWhiteSpace(item.ResourceGroupName))
                        acc.ResourceGroupName = item.ResourceGroupName;
                    if (string.IsNullOrWhiteSpace(acc.ResourceType) && !string.IsNullOrWhiteSpace(item.ResourceType))
                        acc.ResourceType = item.ResourceType;
                }

                acc.Cost += cost;
                foreach (var missingTag in missingTags)
                    acc.MissingTags.Add(missingTag);
            }
            else
            {
                unattributedCost += cost;
                unattributedRowCount++;

                var chargeType = string.IsNullOrWhiteSpace(item.ChargeType) ? "(unknown)" : item.ChargeType;
                var publisherType = string.IsNullOrWhiteSpace(item.PublisherType) ? "(unknown)" : item.PublisherType;
                var groupKey = (chargeType, publisherType);
                if (!unattributedByGroup.TryGetValue(groupKey, out var groupAcc))
                {
                    groupAcc = new UnattributedAccumulator(chargeType, publisherType);
                    unattributedByGroup[groupKey] = groupAcc;
                }

                groupAcc.Cost += cost;
                groupAcc.RowCount++;
            }
        }

        var attributableCost = taggedCost + untaggedCost;
        var netCost = totalBilledCost + creditOrAdjustmentCost;
        var totalCoveragePercent = ComputePercent(taggedCost, totalBilledCost);
        var attributableCoveragePercent = ComputePercent(taggedCost, attributableCost);

        var perTagCoverage = new List<TagCoverageSummary>(normalizedTags.Length);
        for (var i = 0; i < normalizedTags.Length; i++)
        {
            var tagAttributableCost = perTagTagged[i] + perTagUntagged[i];
            perTagCoverage.Add(new TagCoverageSummary(
                TagKey: normalizedTags[i],
                TaggedCost: perTagTagged[i],
                UntaggedCost: perTagUntagged[i],
                UnattributedCost: perTagUnattributed[i],
                TotalCoveragePercent: ComputePercent(perTagTagged[i], totalBilledCost),
                AttributableCoveragePercent: ComputePercent(perTagTagged[i], tagAttributableCost),
                UntaggedResourceCount: perTagUntaggedResources[i].Count));
        }

        var orderedUntagged = untaggedByResource.Values
            .OrderByDescending(u => u.Cost)
            .ThenBy(u => u.ResourceId, StringComparer.OrdinalIgnoreCase);

        var topUntagged = (top > 0 ? orderedUntagged.Take(top) : orderedUntagged)
            .Select(u => new UntaggedResourceSummary(
                ResourceId: u.ResourceId,
                ResourceName: ExtractResourceName(u.ResourceId),
                ResourceGroupName: u.ResourceGroupName,
                ResourceType: u.ResourceType,
                UntaggedCost: u.Cost,
                Currency: u.Currency,
                MissingTags: normalizedTags.Where(t => u.MissingTags.Contains(t)).ToArray()))
            .ToArray();

        var unattributedBreakdown = unattributedByGroup.Values
            .OrderByDescending(g => g.Cost)
            .ThenBy(g => g.ChargeType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.PublisherType, StringComparer.OrdinalIgnoreCase)
            .Select(g => new UnattributedChargeSummary(g.ChargeType, g.PublisherType, g.Cost, g.RowCount))
            .ToArray();

        var (status, message) = EvaluateStatus(
            items.Count,
            totalBilledCost,
            attributableCost,
            taggedCost,
            untaggedCost,
            unattributedCost,
            totalCoveragePercent,
            attributableCoveragePercent,
            minCoveragePercent,
            currency);

        return new AllocationCoverageResult(
            Status: status,
            Message: message,
            Currency: currency,
            MinCoveragePercent: minCoveragePercent,
            TotalBilledCost: totalBilledCost,
            AttributableCost: attributableCost,
            TaggedCost: taggedCost,
            UntaggedCost: untaggedCost,
            UnattributedCost: unattributedCost,
            CreditOrAdjustmentCost: creditOrAdjustmentCost,
            NetCost: netCost,
            TotalCoveragePercent: totalCoveragePercent,
            AttributableCoveragePercent: attributableCoveragePercent,
            TotalRowCount: items.Count,
            ZeroCostRowCount: zeroCostRowCount,
            CreditRowCount: creditRowCount,
            UntaggedResourceCount: untaggedByResource.Count,
            UnattributedRowCount: unattributedRowCount,
            PerTagCoverage: perTagCoverage,
            TopUntaggedResources: topUntagged,
            UnattributedBreakdown: unattributedBreakdown);
    }

    private static (AllocationCoverageStatus Status, string Message) EvaluateStatus(
        int totalRowCount,
        double totalBilledCost,
        double attributableCost,
        double taggedCost,
        double untaggedCost,
        double unattributedCost,
        double? totalCoveragePercent,
        double? attributableCoveragePercent,
        double? minCoveragePercent,
        string currency)
    {
        if (totalBilledCost <= 0)
        {
            var reason = totalRowCount == 0
                ? "No cost rows returned; allocation coverage cannot be evaluated (fail-closed)."
                : "No positive billed spend found in the selected scope; allocation coverage cannot be evaluated (fail-closed).";
            return (AllocationCoverageStatus.NoData, reason);
        }

        // Compare the unrounded coverage ratio so a value like 84.996% cannot round up to pass an 85% gate,
        // while allowing a tiny tolerance so exact matches like 29/100 * 100 (28.999999999999996) pass.
        var rawCoveragePercent = taggedCost / totalBilledCost * 100.0;
        var inv = CultureInfo.InvariantCulture;
        var attributableText = attributableCoveragePercent.HasValue
            ? string.Format(inv, "{0:0.00##}%", attributableCoveragePercent.Value)
            : "N/A";

        if (minCoveragePercent.HasValue)
        {
            var passed = rawCoveragePercent >= minCoveragePercent.Value - 1e-9;
            var status = passed ? AllocationCoverageStatus.Pass : AllocationCoverageStatus.BelowThreshold;
            var outcome = passed ? "meets" : "is below";
            var message = string.Format(
                inv,
                "Dollar-weighted tag coverage {0:0.00##}% {1} minimum {2:0.00##}% (tagged={3:N2} {4}, untagged={5:N2} {4}, unattributed={6:N2} {4}, attributable coverage={7}).",
                totalCoveragePercent!.Value,
                outcome,
                minCoveragePercent.Value,
                taggedCost,
                currency,
                untaggedCost,
                unattributedCost,
                attributableText);
            return (status, message);
        }

        var measuredMessage = string.Format(
            inv,
            "Dollar-weighted tag coverage is {0:0.00##}% of billed spend (tagged={1:N2} {2}, untagged={3:N2} {2}, unattributed={4:N2} {2}, attributable coverage={5}).",
            totalCoveragePercent!.Value,
            taggedCost,
            currency,
            untaggedCost,
            unattributedCost,
            attributableText);

        return (AllocationCoverageStatus.Measured, measuredMessage);
    }

    private static string[] NormalizeTags(IEnumerable<string> tags)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag))
                continue;

            var trimmed = tag.Trim();
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }

        return result.ToArray();
    }

    private static HashSet<string> GetNonEmptyTagKeys(Dictionary<string, string>? tags)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tags == null)
            return keys;

        foreach (var (key, value) in tags)
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                keys.Add(key.Trim());
        }

        return keys;
    }

    private static double? ComputePercent(double numerator, double denominator)
        => denominator > 0 ? numerator / denominator * 100.0 : null;

    private static string ExtractResourceName(string resourceId)
    {
        var parts = resourceId.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : resourceId;
    }

    private sealed class UntaggedAccumulator(string resourceId, string resourceGroupName, string resourceType, string currency)
    {
        public string ResourceId { get; } = resourceId;
        public string ResourceGroupName { get; set; } = resourceGroupName ?? string.Empty;
        public string ResourceType { get; set; } = resourceType ?? string.Empty;
        public string Currency { get; } = currency;
        public double Cost { get; set; }
        public HashSet<string> MissingTags { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class UnattributedAccumulator(string chargeType, string publisherType)
    {
        public string ChargeType { get; } = chargeType;
        public string PublisherType { get; } = publisherType;
        public double Cost { get; set; }
        public int RowCount { get; set; }
    }
}
