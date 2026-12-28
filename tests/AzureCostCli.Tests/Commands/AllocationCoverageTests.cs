using System.Text.Json;
using AzureCostCli.Commands;
using AzureCostCli.Commands.AllocationCoverage;
using AzureCostCli.CostApi;
using AzureCostCli.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Shouldly;
using Spectre.Console.Cli;
using Xunit;

namespace AzureCostCli.Tests.Commands;

[Collection("ConsoleOutputTests")]
public class AllocationCoverageTests
{
    private readonly Mock<ICostRetriever> _mockRetriever;

    public AllocationCoverageTests()
    {
        _mockRetriever = new Mock<ICostRetriever>();
        _mockRetriever.SetupProperty(r => r.CostApiAddress, "https://management.azure.com/");
        _mockRetriever.SetupProperty(r => r.HttpTimeout, TimeSpan.FromSeconds(100));
    }

    private static CostResourceItem Resource(
        double cost,
        string resourceId = "/subscriptions/sub1/resourceGroups/rg-app/providers/Microsoft.Compute/virtualMachines/vm1",
        Dictionary<string, string>? tags = null,
        double? costUsd = null,
        string chargeType = "Usage",
        string publisherType = "Azure",
        string resourceGroup = "rg-app",
        string resourceType = "Microsoft.Compute/virtualMachines",
        string currency = "USD") =>
        new(
            Cost: cost,
            CostUSD: costUsd ?? cost,
            ResourceId: resourceId,
            ResourceType: resourceType,
            ResourceLocation: "eastus",
            ChargeType: chargeType,
            ResourceGroupName: resourceGroup,
            PublisherType: publisherType,
            ServiceName: "Virtual Machines",
            ServiceTier: "Standard",
            Meter: "D2s v3",
            Tags: tags!,
            Currency: currency);

    private static CommandContext CreateCommandContext() =>
        new([], Mock.Of<IRemainingArguments>(), "allocationCoverage", null);

    // -----------------------------------------------------------------------
    // Analyzer: dollar-weighting, tagging rules, and unattributed separation
    // -----------------------------------------------------------------------

    [Fact]
    public void Analyze_DollarWeightedNotResourceCount_WeightsByBilledCost()
    {
        // 2 tiny tagged resources ($1 each) vs 1 large untagged resource ($98) => 2% coverage, not 66.7%.
        var resources = new[]
        {
            Resource(1, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Network/networkInterfaces/nic1",
                new Dictionary<string, string> { ["cost-center"] = "cc-100" }),
            Resource(1, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Network/networkInterfaces/nic2",
                new Dictionary<string, string> { ["cost-center"] = "cc-100" }),
            Resource(98, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/big-vm",
                new Dictionary<string, string>())
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"]);

        result.Status.ShouldBe(AllocationCoverageStatus.Measured);
        result.TotalBilledCost.ShouldBe(100);
        result.AttributableCost.ShouldBe(100);
        result.TaggedCost.ShouldBe(2);
        result.UntaggedCost.ShouldBe(98);
        result.UnattributedCost.ShouldBe(0);
        result.TotalCoveragePercent.ShouldBe(2.0);
        result.AttributableCoveragePercent.ShouldBe(2.0);
        result.UntaggedResourceCount.ShouldBe(1);
        result.TopUntaggedResources.ShouldHaveSingleItem().ResourceName.ShouldBe("big-vm");
    }

    [Fact]
    public void Analyze_SeparatesUnattributedSpendAndReconcilesTotals()
    {
        var resources = new[]
        {
            Resource(60, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-tagged",
                new Dictionary<string, string> { ["cost-center"] = "eng" }),
            Resource(20, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-untagged",
                new Dictionary<string, string>()),
            Resource(15, resourceId: "", chargeType: "Purchase", publisherType: "Marketplace"),
            Resource(5, resourceId: "   ", chargeType: "Tax", publisherType: "Azure")
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"]);

        result.TotalBilledCost.ShouldBe(100);
        result.AttributableCost.ShouldBe(80);
        result.TaggedCost.ShouldBe(60);
        result.UntaggedCost.ShouldBe(20);
        result.UnattributedCost.ShouldBe(20);
        (result.TaggedCost + result.UntaggedCost + result.UnattributedCost).ShouldBe(result.TotalBilledCost);
        result.TotalCoveragePercent.ShouldBe(60.0);
        result.AttributableCoveragePercent.ShouldBe(75.0);
        result.UnattributedRowCount.ShouldBe(2);
        result.UnattributedBreakdown.Count.ShouldBe(2);
        result.UnattributedBreakdown[0].ChargeType.ShouldBe("Purchase");
        result.UnattributedBreakdown[0].PublisherType.ShouldBe("Marketplace");
        result.UnattributedBreakdown[0].Cost.ShouldBe(15);
        result.UnattributedBreakdown[1].ChargeType.ShouldBe("Tax");
        result.UnattributedBreakdown[1].Cost.ShouldBe(5);
    }

    [Fact]
    public void Analyze_AllSpendUnattributed_ReportsZeroTotalCoverageAndNullAttributableCoverage()
    {
        var resources = new[]
        {
            Resource(50, resourceId: "", chargeType: "Purchase", publisherType: "Marketplace")
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"], minCoveragePercent: 1);

        result.Status.ShouldBe(AllocationCoverageStatus.BelowThreshold);
        result.TotalCoveragePercent.ShouldBe(0.0);
        result.AttributableCoveragePercent.ShouldBeNull();
        result.UnattributedCost.ShouldBe(50);
    }

    [Fact]
    public void Analyze_EmptyResourceIdWithInheritedTags_CountsAsTaggedAndReconcilesPerTag()
    {
        var resources = new[]
        {
            Resource(40, resourceId: "", chargeType: "Purchase", publisherType: "Azure",
                tags: new Dictionary<string, string> { ["cost-center"] = "platform", ["env"] = "prod" }),
            Resource(35, resourceId: "", chargeType: "Purchase", publisherType: "Marketplace",
                tags: new Dictionary<string, string> { ["cost-center"] = "platform" }),
            Resource(25, "/subscriptions/s/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm1",
                tags: new Dictionary<string, string>())
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center", "env"]);

        result.TotalBilledCost.ShouldBe(100);
        result.TaggedCost.ShouldBe(40);
        result.UntaggedCost.ShouldBe(25);
        result.UnattributedCost.ShouldBe(35);
        result.AttributableCost.ShouldBe(65);
        (result.TaggedCost + result.UntaggedCost + result.UnattributedCost).ShouldBe(result.TotalBilledCost);
        result.TotalCoveragePercent.ShouldBe(40.0);
        result.AttributableCoveragePercent!.Value.ShouldBe(40.0 / 65.0 * 100.0, 1e-12);

        var costCenter = result.PerTagCoverage[0];
        costCenter.TagKey.ShouldBe("cost-center");
        costCenter.TaggedCost.ShouldBe(75);
        costCenter.UntaggedCost.ShouldBe(25);
        costCenter.UnattributedCost.ShouldBe(0);
        costCenter.TotalCoveragePercent.ShouldBe(75.0);
        costCenter.AttributableCoveragePercent.ShouldBe(75.0);

        var env = result.PerTagCoverage[1];
        env.TagKey.ShouldBe("env");
        env.TaggedCost.ShouldBe(40);
        env.UntaggedCost.ShouldBe(25);
        env.UnattributedCost.ShouldBe(35);
        env.TotalCoveragePercent.ShouldBe(40.0);
        env.AttributableCoveragePercent!.Value.ShouldBe(40.0 / 65.0 * 100.0, 1e-12);
    }

    [Fact]
    public void Analyze_MultipleRequiredTags_ComputesCombinedAndPerTagCoverage()
    {
        var resources = new[]
        {
            Resource(50, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-both",
                new Dictionary<string, string> { ["COST-CENTER"] = "cc-1", ["Env"] = "prod" }),
            Resource(30, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-cc-only",
                new Dictionary<string, string> { ["cost-center"] = "cc-1", ["env"] = "   " }),
            Resource(20, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-env-only",
                new Dictionary<string, string> { ["env"] = "dev" })
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center", "env", "Cost-Center"]);

        result.PerTagCoverage.Count.ShouldBe(2);
        result.TaggedCost.ShouldBe(50);
        result.UntaggedCost.ShouldBe(50);
        result.TotalCoveragePercent.ShouldBe(50.0);

        var cc = result.PerTagCoverage[0];
        cc.TagKey.ShouldBe("cost-center");
        cc.TaggedCost.ShouldBe(80);
        cc.UntaggedCost.ShouldBe(20);
        cc.TotalCoveragePercent.ShouldBe(80.0);
        cc.UntaggedResourceCount.ShouldBe(1);

        var env = result.PerTagCoverage[1];
        env.TagKey.ShouldBe("env");
        env.TaggedCost.ShouldBe(70);
        env.UntaggedCost.ShouldBe(30);
        env.TotalCoveragePercent.ShouldBe(70.0);
        env.UntaggedResourceCount.ShouldBe(1);

        result.TopUntaggedResources.Select(r => r.ResourceName).ShouldBe(["vm-cc-only", "vm-env-only"]);
        result.TopUntaggedResources[0].MissingTags.ShouldBe(["env"]);
        result.TopUntaggedResources[1].MissingTags.ShouldBe(["cost-center"]);
    }

    [Fact]
    public void Analyze_CaseCollidingTagKeys_DoesNotThrowAndAcceptsNonWhitespaceValue()
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["env"] = "   ",
            ["Env"] = "prod"
        };

        var result = AllocationCoverageAnalyzer.Analyze([Resource(100, tags: tags)], ["ENV"]);

        result.TaggedCost.ShouldBe(100);
        result.TotalCoveragePercent.ShouldBe(100.0);
    }

    [Fact]
    public void Analyze_NullTagsAndBlankValues_CountAsUntagged()
    {
        var resources = new[]
        {
            Resource(40, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-null", tags: null),
            Resource(60, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-empty",
                tags: new Dictionary<string, string> { ["owner"] = "" })
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["owner"]);

        result.TaggedCost.ShouldBe(0);
        result.UntaggedCost.ShouldBe(100);
        result.TotalCoveragePercent.ShouldBe(0.0);
        result.UntaggedResourceCount.ShouldBe(2);
    }

    [Fact]
    public void Analyze_CreditsAndZeroRows_ExcludedFromDenominatorAndTrackedSeparately()
    {
        var resources = new[]
        {
            Resource(80, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-tagged",
                new Dictionary<string, string> { ["cost-center"] = "cc-1" }),
            Resource(20, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-untagged",
                new Dictionary<string, string>()),
            Resource(-90, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-credit",
                new Dictionary<string, string>(), chargeType: "Credit"),
            Resource(0, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-free",
                new Dictionary<string, string>())
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"]);

        result.TotalBilledCost.ShouldBe(100);
        result.CreditOrAdjustmentCost.ShouldBe(-90);
        result.NetCost.ShouldBe(10);
        result.TotalCoveragePercent.ShouldBe(80.0);
        result.CreditRowCount.ShouldBe(1);
        result.ZeroCostRowCount.ShouldBe(1);
        result.TotalRowCount.ShouldBe(4);
    }

    [Fact]
    public void Analyze_EmptyInput_FailsClosedWithNoDataAndNullPercentages()
    {
        var result = AllocationCoverageAnalyzer.Analyze([], ["cost-center"], minCoveragePercent: 80);

        result.Status.ShouldBe(AllocationCoverageStatus.NoData);
        result.TotalCoveragePercent.ShouldBeNull();
        result.AttributableCoveragePercent.ShouldBeNull();
        result.PerTagCoverage.ShouldHaveSingleItem().TotalCoveragePercent.ShouldBeNull();
        result.Message.ShouldContain("fail-closed");
    }

    [Fact]
    public void Analyze_OnlyZeroAndCreditRows_FailsClosedWithNoDataAndNullPercentages()
    {
        var resources = new[]
        {
            Resource(0, tags: new Dictionary<string, string> { ["cost-center"] = "cc-1" }),
            Resource(-25, chargeType: "Refund")
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"], minCoveragePercent: 50);

        result.Status.ShouldBe(AllocationCoverageStatus.NoData);
        result.TotalCoveragePercent.ShouldBeNull();
        result.AttributableCoveragePercent.ShouldBeNull();
        result.CreditOrAdjustmentCost.ShouldBe(-25);
        result.NetCost.ShouldBe(-25);
    }

    [Fact]
    public void Analyze_UnroundedRatioBelowThreshold_DoesNotRoundUpToPass()
    {
        var resources = new[]
        {
            Resource(84.996, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-tagged",
                new Dictionary<string, string> { ["cost-center"] = "cc-1" }),
            Resource(15.004, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-untagged",
                new Dictionary<string, string>())
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"], minCoveragePercent: 85.0);

        result.TotalCoveragePercent!.Value.ShouldBe(84.996, 1e-9);
        result.Status.ShouldBe(AllocationCoverageStatus.BelowThreshold);
        result.Message.ShouldContain("84.996% is below minimum 85.00%");
    }

    [Fact]
    public void Analyze_ExactCoverageMatchWithFloatingPointError_Passes()
    {
        // 29.0 / 100.0 * 100.0 evaluates to 28.999999999999996 in IEEE 754.
        var resources = new[]
        {
            Resource(29, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-tagged",
                new Dictionary<string, string> { ["cost-center"] = "cc-1" }),
            Resource(71, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-untagged",
                new Dictionary<string, string>())
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"], minCoveragePercent: 29.0);

        result.Status.ShouldBe(AllocationCoverageStatus.Pass);
        result.TotalCoveragePercent!.Value.ShouldBe(29.0, 1e-9);
    }

    [Fact]
    public void Analyze_NearMiss_PreservesUnroundedPercentAndShowsPrecisionInMessage()
    {
        var resources = new[]
        {
            Resource(94.6966, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-tagged",
                new Dictionary<string, string> { ["cost-center"] = "cc-1" }),
            Resource(5.3034, "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-untagged",
                new Dictionary<string, string>())
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"], minCoveragePercent: 94.70);

        result.Status.ShouldBe(AllocationCoverageStatus.BelowThreshold);
        result.TotalCoveragePercent!.Value.ShouldBe(94.6966, 1e-9);
        result.Message.ShouldContain("94.6966% is below minimum 94.70%");
    }

    [Fact]
    public void Analyze_AggregatesDuplicateUntaggedResourceRowsAndRespectsTop()
    {
        var vm1 = "/subscriptions/sub1/resourceGroups/rg1/providers/Microsoft.Compute/virtualMachines/vm-1";
        var vm2 = "/subscriptions/sub1/resourceGroups/rg2/providers/Microsoft.Compute/virtualMachines/vm-2";
        var resources = new[]
        {
            Resource(30, vm1, tags: new Dictionary<string, string> { ["cost-center"] = "cc-1" }, resourceGroup: ""),
            Resource(40, vm1, tags: new Dictionary<string, string> { ["env"] = "prod" }, resourceGroup: "rg1"),
            Resource(50, vm2, tags: new Dictionary<string, string>(), resourceGroup: "rg2")
        };

        var topOne = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center", "env"], top: 1);
        var all = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center", "env"], top: 0);

        topOne.TopUntaggedResources.ShouldHaveSingleItem().ResourceName.ShouldBe("vm-1");
        topOne.TopUntaggedResources[0].UntaggedCost.ShouldBe(70);
        topOne.TopUntaggedResources[0].ResourceGroupName.ShouldBe("rg1");
        topOne.TopUntaggedResources[0].MissingTags.ShouldBe(["cost-center", "env"]);
        all.TopUntaggedResources.Count.ShouldBe(2);
    }

    [Fact]
    public void Analyze_TagAddedMidPeriod_SplitsTaggedAndUntaggedSpendForSameResource()
    {
        var vm1 = "/subscriptions/sub1/resourceGroups/rg1/providers/Microsoft.Compute/virtualMachines/vm-1";
        var resources = new[]
        {
            Resource(40, vm1, tags: new Dictionary<string, string>(), resourceGroup: "rg1"),
            Resource(60, vm1, tags: new Dictionary<string, string> { ["owner"] = "team-a" }, resourceGroup: "rg1")
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["owner"]);

        result.TotalBilledCost.ShouldBe(100);
        result.TaggedCost.ShouldBe(60);
        result.UntaggedCost.ShouldBe(40);
        result.TotalCoveragePercent!.Value.ShouldBe(60.0, 1e-9);
        var topUntagged = result.TopUntaggedResources.ShouldHaveSingleItem();
        topUntagged.ResourceName.ShouldBe("vm-1");
        topUntagged.UntaggedCost.ShouldBe(40);
    }

    [Fact]
    public void Analyze_UseUsd_UsesCostUsdAndSetsCurrencyToUsd()
    {
        var resources = new[]
        {
            Resource(cost: 100, costUsd: 10, resourceId: "/subscriptions/s/resourceGroups/r/providers/p/t/tagged",
                tags: new Dictionary<string, string> { ["cost-center"] = "cc-1" }, currency: "EUR"),
            Resource(cost: 10, costUsd: 90, resourceId: "/subscriptions/s/resourceGroups/r/providers/p/t/untagged",
                tags: new Dictionary<string, string>(), currency: "EUR")
        };

        var result = AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"], useUsd: true);

        result.Currency.ShouldBe("USD");
        result.TotalBilledCost.ShouldBe(100);
        result.TaggedCost.ShouldBe(10);
        result.TotalCoveragePercent.ShouldBe(10.0);
    }

    [Fact]
    public void Analyze_NonFiniteCost_ThrowsInvalidDataException()
    {
        var resources = new[] { Resource(double.NaN) };

        Should.Throw<InvalidDataException>(() => AllocationCoverageAnalyzer.Analyze(resources, ["cost-center"]));
    }

    [Fact]
    public void Analyze_InvalidArguments_Throw()
    {
        Should.Throw<ArgumentException>(() => AllocationCoverageAnalyzer.Analyze([], ["  "]));
        Should.Throw<ArgumentOutOfRangeException>(() => AllocationCoverageAnalyzer.Analyze([], ["env"], minCoveragePercent: 101));
        Should.Throw<ArgumentOutOfRangeException>(() => AllocationCoverageAnalyzer.Analyze([], ["env"], top: -1));
    }

    // -----------------------------------------------------------------------
    // Validation
    // -----------------------------------------------------------------------

    [Fact]
    public void Validate_MissingOrBlankTags_ReturnsError()
    {
        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var noTags = new AllocationCoverageSettings { Subscription = Guid.NewGuid() };
        var blankTag = new AllocationCoverageSettings { Subscription = Guid.NewGuid(), Tags = ["env", "  "] };

        ValidateHelper.CallValidate(command, CreateCommandContext(), noTags).Successful.ShouldBeFalse();
        ValidateHelper.CallValidate(command, CreateCommandContext(), blankTag).Successful.ShouldBeFalse();
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Validate_InvalidMinCoverage_ReturnsError(double minCoverage)
    {
        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = minCoverage
        };

        ValidateHelper.CallValidate(command, CreateCommandContext(), settings).Successful.ShouldBeFalse();
    }

    [Fact]
    public void Validate_FailOnThresholdWithoutMinCoverage_ReturnsError()
    {
        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            FailOnThreshold = true
        };

        var result = ValidateHelper.CallValidate(command, CreateCommandContext(), settings);
        result.Successful.ShouldBeFalse();
        result.Message.ShouldNotBeNull().ShouldContain("--min-coverage");
    }

    [Fact]
    public void Validate_NegativeTop_ReturnsError()
    {
        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            Top = -1
        };

        ValidateHelper.CallValidate(command, CreateCommandContext(), settings).Successful.ShouldBeFalse();
    }

    [Fact]
    public void Validate_CustomTimeframeFromAfterTo_ReturnsError()
    {
        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            Timeframe = TimeframeType.Custom,
            From = new DateOnly(2026, 6, 10),
            To = new DateOnly(2026, 6, 1)
        };

        ValidateHelper.CallValidate(command, CreateCommandContext(), settings).Successful.ShouldBeFalse();
    }

    [Fact]
    public void Validate_ValidSettings_ReturnsSuccess()
    {
        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center", "env"],
            MinCoverage = 85,
            FailOnThreshold = true,
            Top = 5
        };

        ValidateHelper.CallValidate(command, CreateCommandContext(), settings).Successful.ShouldBeTrue();
    }

    // -----------------------------------------------------------------------
    // Command execution & fail-closed behavior
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ExecuteAsync_RequestsMeterDetailsAndPassesWhenCoverageMeetsThreshold()
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new[]
            {
                Resource(90, tags: new Dictionary<string, string> { ["cost-center"] = "eng" }),
                Resource(10, tags: new Dictionary<string, string>())
            });

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = 85,
            FailOnThreshold = true,
            Output = OutputFormat.Text,
            Quiet = true
        };

        var originalOut = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        int exitCode;
        try
        {
            exitCode = await command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        exitCode.ShouldBe(0);
        output.ToString().ShouldContain("Pass");
        _mockRetriever.Verify(r => r.RetrieveCostForResources(
            It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
            It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
            It.IsAny<DateOnly>(), It.IsAny<DateOnly>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_BelowThresholdWithFailOnThreshold_ReturnsExitCode1()
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new[]
            {
                Resource(50, tags: new Dictionary<string, string> { ["cost-center"] = "eng" }),
                Resource(50, tags: new Dictionary<string, string>())
            });

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = 85,
            FailOnThreshold = true,
            Output = OutputFormat.Text,
            Quiet = true
        };

        var originalOut = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        int exitCode;
        try
        {
            exitCode = await command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        exitCode.ShouldBe(1);
        output.ToString().ShouldContain("BelowThreshold");
    }

    [Fact]
    public async Task ExecuteAsync_EmptyReadWithFailOnThreshold_ReturnsExitCode1AndWarnsOnStderr()
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(Array.Empty<CostResourceItem>());

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = 85,
            FailOnThreshold = true,
            Output = OutputFormat.Json,
            Quiet = true
        };

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        int exitCode;
        try
        {
            exitCode = await command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        exitCode.ShouldBe(1);
        output.ToString().ShouldContain("\"NoData\"");
        output.ToString().ShouldContain("\"TotalCoveragePercent\": null");
        error.ToString().ShouldContain("fail-closed");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExecuteAsync_EmptyReadWithQuietAndWithoutFailOnThreshold_SuppressesStderrWarning(
        bool quiet, bool expectsStderrWarning)
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(Array.Empty<CostResourceItem>());

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = 85,
            FailOnThreshold = false,
            Output = OutputFormat.Json,
            Quiet = quiet
        };

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        int exitCode;
        try
        {
            exitCode = await command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        exitCode.ShouldBe(0);
        if (expectsStderrWarning)
            error.ToString().ShouldContain("Allocation coverage warning");
        else
            error.ToString().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_ApiFailure_PropagatesExceptionToFailClosed()
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ThrowsAsync(new HttpRequestException("403 Forbidden"));

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = 85,
            FailOnThreshold = true,
            Output = OutputFormat.Json,
            Quiet = true
        };

        await Should.ThrowAsync<HttpRequestException>(
            () => command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_FailIfOverExceeded_ReturnsExitCode1()
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new[]
            {
                Resource(90, tags: new Dictionary<string, string> { ["cost-center"] = "eng" })
            });

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            MinCoverage = 85,
            FailOnThreshold = true,
            FailIfOver = 50,
            Output = OutputFormat.Text,
            Quiet = true
        };

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        int exitCode;
        try
        {
            exitCode = await command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        exitCode.ShouldBe(1);
        output.ToString().ShouldContain("Pass");
        error.ToString().ShouldContain("Cost threshold exceeded");
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(80, 1)]
    public async Task ExecuteAsync_FailIfOverUsesNetCostIncludingCredits(double limit, int expectedExitCode)
    {
        // 120 in charges - 30 in credits = 90 net cost.
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new[]
            {
                Resource(120, tags: new Dictionary<string, string> { ["cost-center"] = "eng" }),
                Resource(-30, tags: new Dictionary<string, string>(), chargeType: "Credit")
            });

        var command = new AllocationCoverageCommand(_mockRetriever.Object);
        var settings = new AllocationCoverageSettings
        {
            Subscription = Guid.NewGuid(),
            Tags = ["cost-center"],
            FailIfOver = limit,
            Output = OutputFormat.Json,
            Quiet = true
        };

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        int exitCode;
        try
        {
            exitCode = await command.ExecuteAsync(CreateCommandContext(), settings, CancellationToken.None);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        exitCode.ShouldBe(expectedExitCode);
        using var doc = JsonDocument.Parse(output.ToString());
        doc.RootElement.GetProperty("TotalBilledCost").GetDouble().ShouldBe(120);
        doc.RootElement.GetProperty("NetCost").GetDouble().ShouldBe(90);
    }

    [Theory]
    [InlineData(90, 10, 0, "Pass")]
    [InlineData(50, 50, 1, "BelowThreshold")]
    public async Task CommandApp_EndToEndCliBinding_ParsesOptionsAndEnforcesGate(
        double taggedAmount, double untaggedAmount, int expectedExitCode, string expectedStatus)
    {
        _mockRetriever
            .Setup(r => r.RetrieveCostForResources(
                It.IsAny<bool>(), It.IsAny<Scope>(), It.IsAny<string[]>(),
                It.IsAny<MetricType>(), false, It.IsAny<TimeframeType>(),
                It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new[]
            {
                Resource(taggedAmount,
                    "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-tagged",
                    new Dictionary<string, string> { ["cost-center"] = "eng", ["env"] = "prod" }),
                Resource(untaggedAmount,
                    "/subscriptions/sub1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm-untagged",
                    new Dictionary<string, string>())
            });

        var services = new ServiceCollection();
        services.AddSingleton(_mockRetriever.Object);
        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.AddCommand<AllocationCoverageCommand>("allocationCoverage");
        });

        var originalOut = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        int exitCode;
        try
        {
            exitCode = await app.RunAsync(
            [
                "allocationCoverage",
                "--tag", "cost-center",
                "--tag", "env",
                "--min-coverage", "85",
                "--fail-on-threshold",
                "--top", "5",
                "-s", Guid.NewGuid().ToString(),
                "-o", "json",
                "--quiet"
            ]);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        exitCode.ShouldBe(expectedExitCode);
        using var doc = JsonDocument.Parse(output.ToString());
        doc.RootElement.GetProperty("Status").GetString().ShouldBe(expectedStatus);
        doc.RootElement.GetProperty("PerTagCoverage").GetArrayLength().ShouldBe(2);
    }

    [Theory]
    [InlineData("100000", 0)]
    [InlineData("1", 1)]
    public async Task CommandApp_FailIfOver_IsSupportedWithDemoData(string limit, int expectedExitCode)
    {
        var noAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

        var result = await CommandRunner.Run(
            noAzure,
            ["allocationCoverage", "--demo", "--tag", "owner", "--fail-if-over", limit, "-o", "json"]);

        result.ExitCode.ShouldBe(expectedExitCode);
        result.Error.ShouldContain("Demo data:");
        using var doc = JsonDocument.Parse(result.Output);
        doc.RootElement.GetProperty("Status").GetString().ShouldBe("Measured");
    }

    [Fact]
    public async Task CommandApp_Demo_EvaluatesCoverageWithoutCallingAzure()
    {
        var noAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;

        var result = await CommandRunner.Run(
            noAzure,
            ["allocationCoverage", "--demo", "--tag", "owner", "--min-coverage", "80", "-o", "json"]);

        result.ExitCode.ShouldBe(0);
        result.Error.ShouldContain("Demo data:");
        using var doc = JsonDocument.Parse(result.Output);
        doc.RootElement.GetProperty("TotalBilledCost").GetDouble().ShouldBeGreaterThan(0);
        doc.RootElement.GetProperty("PerTagCoverage").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task CommandApp_Input_ReadsCostByResourceJsonWithoutCallingAzure()
    {
        var noAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;
        var expected = await CommandRunner.Run(
            noAzure,
            ["allocationCoverage", "--demo", "--tag", "owner", "--min-coverage", "80", "-o", "json", "--quiet"]);
        var resourceJson = await CommandRunner.Run(
            noAzure,
            ["costByResource", "--demo", "-o", "json", "--quiet"]);

        var actual = await CommandRunner.Run(
            noAzure,
            ["allocationCoverage", "--input", "-", "--tag", "owner", "--min-coverage", "80", "-o", "json", "--quiet"],
            resourceJson.Output);

        actual.ExitCode.ShouldBe(0);
        actual.Output.ShouldBe(expected.Output);
    }

    [Fact]
    public async Task CommandApp_Input_RejectsCostByResourceWithoutMeterDetails()
    {
        var noAzure = new Mock<ICostRetriever>(MockBehavior.Strict).Object;
        var resourceJson = await CommandRunner.Run(
            noAzure,
            ["costByResource", "--demo", "--exclude-meter-details", "-o", "json", "--quiet"]);

        var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
            CommandRunner.Run(
                noAzure,
                ["allocationCoverage", "--input", "-", "--tag", "owner", "-o", "json", "--quiet"],
                resourceJson.Output));

        exception.Message.ShouldContain("--exclude-meter-details");
    }

    [Fact]
    public async Task CommandApp_InvalidMinCoverageWithDemo_FailsBeforePrintingDemoNotice()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Mock<ICostRetriever>(MockBehavior.Strict).Object);
        var app = new CommandApp(new TypeRegistrar(services));
        app.Configure(config =>
        {
            config.PropagateExceptions();
            config.AddCommand<AllocationCoverageCommand>("allocationCoverage");
        });

        var originalErr = Console.Error;
        using var error = new StringWriter();
        Console.SetError(error);
        try
        {
            var exception = await Should.ThrowAsync<CommandRuntimeException>(() =>
                app.RunAsync(["allocationCoverage", "--demo", "--tag", "owner", "--min-coverage", "150"]));

            exception.Message.ShouldContain("--min-coverage");
            error.ToString().ShouldNotContain("Demo data:");
        }
        finally
        {
            Console.SetError(originalErr);
        }
    }
}
