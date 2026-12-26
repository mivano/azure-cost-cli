using System.Text.Json.Serialization;

namespace AzureCostCli.Commands.AllocationCoverage;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AllocationCoverageStatus
{
    NoData,
    Measured,
    Pass,
    BelowThreshold
}

public record AllocationCoverageResult(
    AllocationCoverageStatus Status,
    string Message,
    string Currency,
    double? MinCoveragePercent,
    double TotalBilledCost,
    double AttributableCost,
    double TaggedCost,
    double UntaggedCost,
    double UnattributedCost,
    double CreditOrAdjustmentCost,
    double NetCost,
    double? TotalCoveragePercent,
    double? AttributableCoveragePercent,
    int TotalRowCount,
    int ZeroCostRowCount,
    int CreditRowCount,
    int UntaggedResourceCount,
    int UnattributedRowCount,
    IReadOnlyList<TagCoverageSummary> PerTagCoverage,
    IReadOnlyList<UntaggedResourceSummary> TopUntaggedResources,
    IReadOnlyList<UnattributedChargeSummary> UnattributedBreakdown);

public record TagCoverageSummary(
    string TagKey,
    double TaggedCost,
    double UntaggedCost,
    double UnattributedCost,
    double? TotalCoveragePercent,
    double? AttributableCoveragePercent,
    int UntaggedResourceCount);

public record UntaggedResourceSummary(
    string ResourceId,
    string ResourceName,
    string ResourceGroupName,
    string ResourceType,
    double UntaggedCost,
    string Currency,
    IReadOnlyList<string> MissingTags);

public record UnattributedChargeSummary(
    string ChargeType,
    string PublisherType,
    double Cost,
    int RowCount);
