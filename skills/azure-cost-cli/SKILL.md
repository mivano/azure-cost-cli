---
name: azure-cost-cli
license: Apache-2.0
description: Reads Azure costs with the azure-cost command line tool (Azure Cost CLI). Use when the user asks what an Azure subscription, resource group, resource, service or tag costs, why Azure costs went up or down, which resources are the most expensive, whether a budget is exceeded, or wants a cost report or a cost check in a pipeline.
---

# Azure Cost CLI

`azure-cost` gets costs from the Azure Cost Management API. It only reads data and changes nothing in Azure. Run `azure-cost <command> --help` for all options.

## Before you start

1. Run `azure-cost --version`. If the tool is missing, ask the user before you install it: `dotnet tool install --global azure-cost-cli` (needs .NET 10).
2. The tool uses the login of the Azure CLI. Check it with `az account show`. **Never run `az login`, `az logout` or `az account set` without asking the user.** Use `-s <subscription-id>` to choose a subscription, and tell the user which one you used.
3. To try a command without Azure, add `--demo`. That data is invented: never present it as real costs. `what-if` and `regions` do not support it.

## Get the data once

Azure limits the number of requests, so a call can wait for minutes. Save JSON to a file and use it again:

```bash
azure-cost accumulatedCost -s <subscription-id> -o json --quiet > costs.json
azure-cost accumulatedCost --input costs.json -o json --quiet --query "byServiceNames[:5].[ServiceName, Cost]"
```

- Put the scope, period, `--filter`, `--metric` and `--dimension` in the first call. They give an error with `--input`.
- Do not use `--query`, `--top` or `--exclude-meter-details` for the file you save.
- Save files outside a git repository, or make sure that they are not committed.
- Do not use `--debug` with JSON output, as it also writes to stdout.
- Do not run calls to Azure in parallel.

## Which command

| Question | Command | With `--input`, reads the output of |
|----------|---------|-------------------------------------|
| Total, forecast, per service, location or resource group | `accumulatedCost` | `accumulatedCost` |
| Which resources cost the most | `costByResource` | `costByResource` |
| Costs per team, project or environment | `costByTag --tag <key>` | `costByResource` |
| Dollar-weighted required tag allocation coverage | `allocationCoverage --tag <key>` | `costByResource` |
| Costs per day | `dailyCosts --dimension <name>` | `dailyCosts` |
| Unexpected changes | `detectAnomalies` | `dailyCosts` |
| What changed between two periods | `diff` | none, use `--compare-from` and `--compare-to` with two `accumulatedCost` files |
| Budgets | `budgets` | `budgets` |
| Check in a pipeline | `threshold ...`, or `--fail-if-over <amount>` | `--fail-if-over` only |

Useful dimensions: `ResourceGroupName` (default), `ServiceName`, `ResourceId`, `MeterCategory`, `ResourceLocation`.

Period: `--from 2026-12-01 --to 2026-12-25`. Or use `-t TheLastMonth`, `-t MonthToDate` and so on. The default is the billing month until today. `budgets`, `regions`, and `diff` with files give an error with a period, `--filter` or `--metric`. `threshold daily-change` and `weekly-average` have a fixed period, and `what-if` only takes `--from` and `--to`.

Filter: `--filter "ResourceGroupName=rg-a;rg-b" --filter "owner=team"`. A name that is not a known property is a tag.

For `diff`, `-o csv` has the costs in both periods and the change. `-o json` only has the change:

```bash
azure-cost diff --source-from 2026-10-01 --source-to 2026-10-31 --from 2026-11-01 --to 2026-11-30 -o csv --csv-culture en-US --quiet
```

## JSON output

Names are case-sensitive, also in `--query` (JMESPath).

- `accumulatedCost`: object with `totals` (`todaysCost`, `yesterdayCost`, `lastSevenDaysCost`, `lastThirtyDaysCost`, `totalCostInTimeframe`, `anchorDate`: the day the first four count back from, today (UTC), or the last day with costs when the period has ended), `cost[]` and `forecastedCosts[]` (`Date`, `Cost`, `Currency`, `CostUsd`), `forecastHasCostUsd` (when false or missing, do not use `CostUsd` of the forecast), `byServiceNames[]` (`ServiceName`), `ByLocation[]` (`Location`), `ByResourceGroup[]` (`ResourceGroup`), `subscription`, `query`.
- `dailyCosts`: list of days with `Date`, `Dimension` and `Items[]` (`Name`, `Cost`, `Currency`, `CostUsd`).
- `costByResource`: list with `ResourceId`, `ResourceType`, `ResourceGroupName`, `ServiceName`, `Meter`, `Tags`, `Cost`, `CostUSD`, `Currency`. There is a row per meter, so add them up per `ResourceId`. Ignore case when you compare a `ResourceId`, as Azure returns the same ID in different cases. With `--exclude-meter-details` there is one row per resource and currency, with only the tags that all its rows share.
- `costByTag`: object with tag, then value, then a list of resources. Use `-o text` for the totals per value.
- `allocationCoverage`: object with `Status` (`NoData`, `Measured`, `Pass`, `BelowThreshold`), `Message`, `Currency`, `MinCoveragePercent`, `TotalBilledCost`, `AttributableCost`, `TaggedCost`, `UntaggedCost`, `UnattributedCost`, `CreditOrAdjustmentCost`, `NetCost`, unrounded `TotalCoveragePercent` and `AttributableCoveragePercent`, `PerTagCoverage[]`, `TopUntaggedResources[]`, and `UnattributedBreakdown[]`.
- `detectAnomalies`: list with `Name`, `DetectionDate`, `AnomalyType` (0 new, 1 removed, 2 significant change, 3 steady growth), `CostDifference`, `Currency`, `Message`, and `Data` with all days. Leave out `Data` with `--query "[].{Name: Name, Date: DetectionDate, Type: AnomalyType, Difference: CostDifference, Currency: Currency, Message: Message}"`.
- `budgets`: list with `Name`, `Amount`, `TimeGrain`, `CurrentSpendAmount`, `ForecastAmount`, `Notifications`.
- `threshold`: object with `SubCommand`, `IsThresholdExceeded`, `ActualValue`, `ThresholdValue`, `Message` and `Unit` (`%` or the currency of both values). With both `--percentage` and `--fixed-amount`, the values are percentages, unless only the amount triggered.

## Before you draw a conclusion

- **Recent days are incomplete.** Costs arrive 8 to 24 hours later, and up to 72 hours for pay-as-you-go. Never conclude that costs dropped from today or yesterday. End the period at least two days ago to compare, and compare periods of the same length.
- **Actual or amortized.** The default `ActualCost` shows a reservation or savings plan on the day of purchase. `-m AmortizedCost` spreads it over the term. Say which one you used.
- **Currency.** Always name it. Costs are in the billing currency, or in dollars with `--useUSD`. The rows in JSON and CSV always have both (`Cost` with `Currency`, and the amount in dollars). Do not add up different currencies: use `--useUSD` when there are several. `budgets` and `what-if` ignore `--useUSD`.
- **Tags.** `(untagged)` costs belong to no value. Mention them. Tags only count from the moment they were set.
- **Forecasts** are estimates by Azure. Costs exclude taxes, credits and support charges, so they can differ from the invoice.

## Checks and exit codes

```bash
azure-cost accumulatedCost --input costs.json -o text --quiet --fail-if-over 500
azure-cost allocationCoverage --input resources.json --tag owner --min-coverage 85 --fail-on-threshold -o json --quiet
azure-cost threshold service-spike --percentage 50 --from 2026-12-01 --to 2026-12-25 --fail-on-threshold -o json --quiet
```

0 is OK, 1 is over the limit, and 255 (-1) is an error. `threshold forecast-deviation` gives 255 when there are costs but no forecast: read stderr to see whether Azure has none or the request failed. With `--useUSD`, commands also give 255 when Azure has no amounts in dollars. Without it, output with totals gives 255 when the costs are in different currencies: `-o console`, `text` and `markdown`, `accumulatedCost -o json`, `costByResource --top`, `diff`, `threshold`, `allocationCoverage` and `--fail-if-over`. Nothing was checked, so add `--useUSD`. Other JSON and CSV lists have a row per currency, and `detectAnomalies` looks at each currency separately. Without `--fail-on-threshold`, `threshold` and `allocationCoverage` return 0 also when the limit is exceeded or coverage is below `--min-coverage`. `--fail-if-over` only works for `accumulatedCost`, `costByResource`, `costByTag`, `allocationCoverage` and `dailyCosts`.

An empty limit, date or scope, such as `--fail-if-over "$LIMIT"` with a variable that is not set, is an error too.

## Errors

Errors are on stderr. Read them before you try again.

- **Sign-in, 401 or `AADSTS`**: ask the user to sign in, if needed with `az login --tenant <tenant>`.
- **403**: the user needs the Cost Management Reader or Reader role on the scope. Do not try to assign roles yourself.
- **429**: the tool already waited and tried again. Wait as long as the message says. Do not repeat the call in a loop. Use a saved file or a shorter period.
- **Timeout**: use a shorter period or a higher `--httpTimeout`.

## Keep it confidential

Costs, subscription IDs, resource names and tags are confidential, and budgets contain e-mail addresses. Do not post them in issues, pull requests, chats or other services unless the user asks for that.
