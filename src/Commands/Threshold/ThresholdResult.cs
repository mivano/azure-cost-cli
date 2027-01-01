namespace AzureCostCli.Commands.Threshold;

/// <param name="Unit">The unit of both values: % or a currency.</param>
public record ThresholdResult(
    string SubCommand,
    bool IsThresholdExceeded,
    double? ActualValue,
    double? ThresholdValue,
    string Message,
    string? Unit = null);
