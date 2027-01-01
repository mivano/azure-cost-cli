# Azure Cost CLI

[![NuGet Badge](https://img.shields.io/nuget/dt/azure-cost-cli)](https://www.nuget.org/packages/azure-cost-cli)
[![Latest release](https://img.shields.io/github/v/release/mivano/azure-cost-cli)](https://github.com/mivano/azure-cost-cli/releases/latest)
[![Latest build](https://img.shields.io/github/actions/workflow/status/mivano/azure-cost-cli/dotnet.yml)](https://github.com/mivano/azure-cost-cli/actions/workflows/dotnet.yml)

A command line tool that shows the costs of your Azure subscription, resource group or billing account. It uses the Azure Cost Management API. It shows costs per service, location, resource, tag and day, compares periods, finds anomalies, and lists budgets. The output is text and charts in the console, or JSON, CSV, Markdown or plain text to use in scripts and pipelines.

![Overview of the accumulated costs: totals, a chart with the costs per day and the forecast, and bars per service, location and resource group.](docs/screenshots/accumulated-cost.png)

All pictures and examples on this page use the invented data of [`--demo`](#try-it-without-azure).

**Contents:** [Installation](#installation) · [Quick start](#quick-start) · [Authentication](#authentication) · [Available commands](#available-commands) · [Charts](#charts) · [Output formats](#output-formats) · [Saved data](#use-saved-data) · [Incomplete days](#incomplete-days) · [CI/CD](#cicd-cost-gates) · [Configuration](#configuration-file) · [Troubleshooting](#troubleshooting) · [How it works](#how-it-works) · [AI agents](#use-with-ai-agents)

## Installation

You need the .NET 10 runtime or newer. .NET 8 is no longer supported. Install the tool with the .NET SDK:

```bash
dotnet tool install --global azure-cost-cli
```

### Upgrading

```bash
dotnet tool update --global azure-cost-cli
```

Show the installed version with `azure-cost --version`, without a command or other options. Add `--version <version>` to `dotnet tool update` to install a specific version. Add `--no-cache` when the latest version is not found.

## Quick start

### Try it without Azure

Add `--demo` to see invented costs. You need no subscription and no login:

```bash
azure-cost --demo
azure-cost accumulatedCost --demo --chart treemap
azure-cost dailyCosts --demo --dimension ServiceName
azure-cost diff --demo --chart treemap
```

`--demo` works with all commands that show the costs of a subscription. `regions` and `what-if` do not support it. A notice on stderr tells that the data is invented; `--quiet` hides it. The data depends on the current date.

### With your own costs

```bash
az login
azure-cost
```

Without a command, the tool runs `accumulatedCost`. Without a subscription, it uses the active one of the Azure CLI.

## Usage

```bash
azure-cost --help
azure-cost dailyCosts --help
```

The first command lists all commands. The second lists the options of one command. The most used options are:

| Option | Description |
|--------|-------------|
| `-s`, `--subscription` | The subscription ID. The default is the active subscription of the Azure CLI. |
| `-g`, `--resource-group` | Only this resource group. Use it together with `-s`. |
| `-b`, `--billing-account` | Use a billing account instead of a subscription. |
| `-e`, `--enrollment-account` | Use an enrollment account, together with `-b`. |
| `-t`, `--timeframe`, `--from`, `--to` | The period, see [Timeframe](#timeframe). |
| `-m`, `--metric` | `ActualCost` (default) or `AmortizedCost`. Amortized costs spread the purchase of reservations and savings plans over their term. |
| `--useUSD` | Show US dollars instead of the billing currency. Gives an error when Azure has no amounts in dollars. The JSON and CSV output keep the rows in the billing currency, with the dollars next to them. `detectAnomalies` is completely in dollars. Also use it for [costs in different currencies](#different-currencies). `budgets` and `what-if` always show the billing currency. |
| `--filter` | Only the costs that match, see [Filter](#filter). |
| `-o`, `--output` | The [output format](#output-formats). |
| `--query` | A JMESPath expression for JSON output, see [Query](#query). |
| `--chart` | Another [chart](#charts) in the console output. |
| `--others-cutoff` | The number of items to show before the rest becomes "Others". The default is 10. |
| `--input` | Use [saved data](#use-saved-data) instead of Azure. |
| `--demo` | Use invented data instead of Azure. |

### Global flags

| Flag | Description |
|------|-------------|
| `--no-color` | No colors and escape codes. |
| `--quiet` | No status and progress messages, only the output. Errors are still shown. |
| `--debug` | More details, such as the full error. It also writes to stdout, so do not combine it with output for another program. |

### Timeframe

The default is the billing month until today. Use `-t` for another period: `BillingMonthToDate`, `MonthToDate`, `WeekToDate`, `TheLastMonth`, `TheLastBillingMonth` or `Custom`. These are the periods of the [query API](https://learn.microsoft.com/en-us/rest/api/cost-management/query/usage?tabs=HTTP#timeframetype).

For your own period, use `--from` and `--to`, with dates like `2026-12-01`:

```bash
azure-cost accumulatedCost --from 2026-12-01 --to 2026-12-25
```

With only `--from`, the period ends today. With only `--to`, it starts on the first day of the previous month.

Commands that do not use the period, `--filter` or `--metric` give an error when you add them: `budgets`, `regions` and [`diff` with files](#file-based-comparison). `threshold daily-change` and `weekly-average` refuse only the period, and `what-if` refuses `-t`. Values from the [configuration file](#configuration-file) never give this error.

### Filter

```bash
azure-cost --filter "ResourceGroupName=rg-data-prod;rg-ai-poc" --filter "owner=team-data"
```

This shows the costs of resources in one of the two resource groups that also have the tag `owner` with the value `team-data`. Separate values with `;` (or). Use `--filter` more than once to combine filters (and).

These names are properties, and case-sensitive: `ResourceGroupName`, `ResourceLocation`, `ResourceId`, `ResourceType`, `ServiceName`, `ServiceTier`, `ServiceFamily`, `MeterCategory`, `MeterSubCategory`, `ChargeType`, `PublisherType`, `BillingPeriod`, `InvoiceId`, `CustomerName` and `PartnerName`. Every other name is a tag.

Azure applies the filter, so it returns less data. `--query` changes the output after the data is received.

### Query

`--query` filters or reshapes the JSON output with a [JMESPath](https://jmespath.org) expression. Names are case-sensitive.

```bash
azure-cost -o json --query "totals.yesterdayCost"
```

```json
134.4822
```

```bash
azure-cost -o json --query "ByResourceGroup[*].[ResourceGroup, Cost]"
```

```json
[["rg-webshop-prod",1400.7289],["rg-platform-prod",839.3138],["rg-data-prod",808.7421],["rg-monitoring",401.6223],["rg-webshop-test",264.072],["rg-legacy-reports",152.4596],["rg-ai-poc",119.72]]
```

The tool uses [JmesPath.Net](https://github.com/jdevillard/JmesPath.Net). If an expression does not work there, please report it in that project.

## Authentication

The tool uses the login of the Azure CLI first. Run `az login`, with `--tenant <tenant>` when the subscription is in another tenant.

Without the Azure CLI, it uses [`DefaultAzureCredential`](https://learn.microsoft.com/en-us/dotnet/azure/sdk/authentication/credential-chains#defaultazurecredential-overview), which supports environment variables and managed identities, among others. In that case, always give the scope, such as `-s`.

You need at least the **Cost Management Reader** or **Reader** role on the subscription or resource group. Billing scopes have their own roles, and an administrator can turn off the view of costs. See [Assign access to Cost Management data](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/assign-access-acm-data).

> **Not every subscription type is supported** by the Cost Management API, such as some sponsored subscriptions. Get the quota ID with this command and look it up in the [list of supported offers](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/understand-cost-mgt-data#supported-microsoft-azure-offers):
>
> ```bash
> az account subscription show --subscription-id <id> --query "subscriptionPolicies.quotaId" -o tsv
> ```

For Azure Government or Azure China, set the address of the API, ending with `/`: `--costApiBaseAddress https://management.usgovcloudapi.net/`. `what-if` also has `--priceApiBaseAddress`.

## Available commands

| Command | Shows |
|---------|-------|
| [`accumulatedCost`](#accumulated-cost) | Totals, forecast, and costs per service, location and resource group (default) |
| [`costByResource`](#cost-by-resource) | Costs per resource |
| [`costByTag`](#cost-by-tag) | Costs per value of a tag |
| [`allocationCoverage`](#allocation-coverage) | Share of the costs that has the required tags |
| [`dailyCosts`](#daily-costs) | Costs per day |
| [`detectAnomalies`](#detect-anomalies) | Unexpected changes in the daily costs |
| [`budgets`](#budgets) | Budgets, spending and forecast |
| [`diff`](#diff) | Differences between two periods |
| [`regions`](#regions) | Azure regions |
| [`what-if`](#what-if-scenarios) | Prices in other regions or with a Dev/Test subscription |
| [`threshold`](#threshold-checks) | Checks for pipelines |

### Accumulated Cost

The costs since the start of the period, with the forecast when Azure has one.

```bash
azure-cost accumulatedCost -s 00000000-0000-0000-0000-000000000000
```

"Today", "Yesterday", "Last 7 days" and "Last 30 days" only include days in the chosen period. The day they count back from depends on the period:

- The period is still running: today (UTC). Azure usually has no costs for today yet, so "Today" is then 0.
- The period has ended (`--to` is before today, or `TheLastMonth`): the last day with costs. `text` and `markdown` then show the dates (`2026-03-31`) instead of "Today" and "Yesterday".

The `json` output has this day as `totals.anchorDate`. The `console` output always counts from the last day with costs. `diff -o json` always counts from today.

`--chart treemap` shows boxes, where a bigger box means a bigger cost. Credits, and amounts that are too small to draw, are listed below the chart:

![Three treemaps with the costs per service, location and resource group.](docs/screenshots/accumulated-cost-treemap.png)

`--chart cumulative` compares the costs so far, and the forecast, with your budgets:

![Rising area with the costs of this month and the forecast, below a line for the monthly budget.](docs/screenshots/accumulated-cost-cumulative.png)

It only shows budgets for exactly the same costs and period. A monthly budget is not shown when you use `--filter`, or when the period does not start on the first day of the month.

### Cost By Resource

```bash
azure-cost costByResource --exclude-meter-details --top 4
```

![Table of the four most expensive resources with type, location, resource group, tags and cost.](docs/screenshots/cost-by-resource.png)

- Without `--exclude-meter-details`, there is a row per meter of each resource. The `console` and `text` output show each resource once, with its total and its meters below it. With `--exclude-meter-details`, each resource is listed once for each currency (resource IDs are compared without regard to case), its costs are summed and its locations are combined. Only the tags that are the same on all rows of the resource are shown, so a tag that changed during the period, or is missing on any one row, is left out. JSON has the most details.
- `--top 10` shows only the first 10 resources. `0` shows all (default).
- `--sort` is `cost` (default, highest first), `cost-asc`, `name`, `resource-group`, `resource-type` or `location`.
- Terminals that support links open the resource in the Azure portal when you click its name. With `--input` and a file from Azure Government or Azure China, add the same `--costApiBaseAddress` as when you made the file, as the file does not contain it.
- The `ResourceId` contains the subscription, resource group and name: `/subscriptions/{subscriptionId}/resourceGroups/{resourceGroup}/providers/{namespace}/{type}/{name}`.

`--chart treemap` shows each resource group as a box, with its resources inside:

![Treemap of resource groups with a box for each resource.](docs/screenshots/cost-by-resource-treemap.png)

`--chart pareto` shows which resources make up most of the costs. The percentages are running totals, and the resources that make up the first 80% are highlighted:

![Bars of resources sorted by cost, with running totals up to 100 percent.](docs/screenshots/cost-by-resource-pareto.png)

### Cost By Tag

```bash
azure-cost costByTag --tag cost-center --filter "ResourceGroupName=rg-data-prod;rg-legacy-reports"
```

![Tree with a table of resources for the value data of the tag cost-center, and one for untagged resources.](docs/screenshots/cost-by-tag.png)

Use `--tag` more than once for more tags. Resources without the tag are in the group `(untagged)`. Hide them with `--include-untagged false`. If the tags of a resource changed during the period, its costs are split over the values it had. Azure only adds tags to costs [from the moment you set them](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/understand-cost-mgt-data#how-tags-are-used-in-cost-and-usage-data).

`-o text` gives a short list. This is the output without the filter:

```text
Tag: cost-center

  webshop: 1,664.80 EUR (9 resources)
  platform: 1,240.94 EUR (6 resources)
  data: 808.74 EUR (3 resources)
  (untagged): 152.46 EUR (2 resources)
  innovation: 119.72 EUR (2 resources)
```

### Allocation Coverage

Checks what share of the costs has all required tags. Costs without a resource ID and without the required tags, such as tax, support or some marketplace charges, are shown separately as unattributed. Credits and refunds are excluded from the coverage percentage so they cannot hide untagged spend. When there are no positive costs, the status is `NoData` instead of 100%.

```bash
azure-cost allocationCoverage --tag cost-center --tag owner --min-coverage 85 --fail-on-threshold
```

Use `--tag` more than once for more required tags. With `--fail-on-threshold` (which needs `--min-coverage`), the exit code is 1 when coverage is below `--min-coverage` or when the status is `NoData`. `--top` limits the list of untagged resources (`0` shows all, default `10`).

Costs in different currencies give an error (exit code -1), as the tool cannot add them. Use `--useUSD` to check them in dollars.

### Daily Costs

The costs per day, split by a dimension. The default dimension is `ResourceGroupName`.

```bash
azure-cost dailyCosts --dimension ServiceName
```

![Bar for each day of the month, with a color per service, and the total and average below.](docs/screenshots/daily-costs.png)

Other dimensions are `ResourceGroup`, `ResourceLocation`, `ConsumedService`, `ResourceType`, `ResourceId`, `MeterId`, `BillingMonth`, `MeterCategory`, `MeterSubcategory`, `Meter`, `AccountName`, `DepartmentName`, `SubscriptionId`, `SubscriptionName`, `ServiceTier`, `EnrollmentAccountName`, `BillingAccountId`, `ResourceGuid`, `BillingPeriod`, `InvoiceNumber`, `ChargeType`, `PublisherType`, `ReservationId`, `ReservationName`, `Frequency`, `PartNumber`, `CostAllocationRuleName`, `MarkupRuleName`, `PricingModel`, `BenefitId` and `BenefitName`. Which ones work depends on your type of subscription. The demo data has fewer.

`--chart calendar` shows which days were expensive:

```bash
azure-cost dailyCosts --chart calendar --from 2026-09-19 --to 2026-12-27
```

![Calendar with a square for each day, where a brighter square means higher costs.](docs/screenshots/daily-costs-calendar.png)

`--chart heatmap` shows which item caused a peak:

![Heatmap with a row per resource group and a column per day.](docs/screenshots/daily-costs-heatmap.png)

`--chart sparkline` shows the trend of each item:

![Table with a small trend line per resource group.](docs/screenshots/daily-costs-sparkline.png)

When there are more days than fit, the heatmap and the sparklines show averages over one or more weeks.

#### Include Tags

`--includeTags` adds the tags of the dimension to JSON and CSV output of `dailyCosts`, for example for Power BI. CSV gets a column per tag:

```bash
azure-cost dailyCosts --includeTags -o csv --csv-culture en-US
```

```csv
Name,Date,Cost,Currency,CostUsd,cost-center,environment,owner
rg-webshop-prod,12/1/2026,51.48280000,EUR,60.23490000,webshop,prod,team-shop
rg-webshop-test,12/1/2026,11.49900000,EUR,13.45380000,webshop,test,team-shop
```

### Detect Anomalies

Looks for unexpected changes in the daily costs of each item in a dimension.

```bash
azure-cost detectAnomalies
```

![Anomalies per resource group, each with a chart of the daily costs around the anomaly.](docs/screenshots/detect-anomalies.png)

It finds:

- **New costs** that were not there before.
- **Removed costs.** This can mean that something stopped by mistake.
- **Significant changes.** A day is compared with the same weekday in earlier weeks (median and MAD). This needs about two weeks of data. With less than a week of data, or when there is no earlier day to compare with, it compares with the previous day.
- **Steady growth** over a number of days.

| Option | Default | Description |
|--------|---------|-------------|
| `--dimension` | `ResourceGroupName` | How to group the costs, as for [`dailyCosts`](#daily-costs). |
| `--recent-activity-days` | `7` | The number of days that count as recent. |
| `--significant-change` | `0.75` | The change that counts as significant (0.75 is 75%). |
| `--steady-growth-days` | `7` | The number of days for steady growth. |
| `--threshold-cost` | `2` | Lower costs are ignored. |
| `--exclude-removed-costs` | `false` | Do not report removed costs. |
| `--ingestion-lag-days` | `2` | Report removed costs this many days later, as recent days can be [incomplete](#incomplete-days). `0` reports them at once. |

`--chart sparkline` gives a shorter overview, with the day of the anomaly in red:

![Table of anomalies, each with a small trend line and a message.](docs/screenshots/detect-anomalies-sparkline.png)

> The text in `Message` can change between versions. In JSON and CSV, use the other fields. `AnomalyType` in JSON is a number: 0 new, 1 removed, 2 significant change, 3 steady growth. `Currency` in JSON is the currency of `CostDifference`. The CSV output only has it, as the last column, when there are costs in several currencies.

### Budgets

```bash
azure-cost budgets
```

![Table of three budgets with status, spending, forecast and remaining amount, and a table with their notifications.](docs/screenshots/budgets.png)

The status is **OK** below 80% of the budget, **AT-RISK** from 80%, and **EXCEEDED** from 100%.

`--chart gauge` shows the spending, and the forecast in a lighter shade. The arrow shows where you would be when you spend the same amount every day. It is left out when the start of the budget period is not known, such as for budgets per billing month, and with `--input`, as the file does not tell when it was saved.

![Bar for each budget with the spending, the forecast and an arrow for an even pace.](docs/screenshots/budgets-gauge.png)

### Diff

Compares two periods. `--source-from` and `--source-to` are the period to compare with, `--from` and `--to` the target period:

```bash
azure-cost diff --source-from 2026-10-01 --source-to 2026-10-31 --from 2026-11-01 --to 2026-11-30
```

![Tables per service, location and resource group with the costs in both periods and the change.](docs/screenshots/diff.png)

The pictures in this section show `azure-cost diff --demo`, which compares the last 30 days with the 30 days before. With `--demo` and only `--to`, the target period is the 30 days until that date. With only `--from`, it runs from that date until today. The source period is then the same number of days before it.

`--chart treemap` shows what changed and how much it matters. The size of a box is the cost in the target period. The color and the text show the change: red is higher, blue is lower, in steps at 5%, 25% and 50%. Items without earlier costs are marked "new". Removed items and credits are listed below the chart.

```bash
azure-cost diff --chart treemap
```

![Treemaps where red boxes are services, locations and resource groups with higher costs, and blue boxes have lower costs.](docs/screenshots/diff-treemap.png)

`--chart waterfall` shows which items made the total go up or down. When the changes are small compared to the total, the bars do not start at zero. The chart then shows a break and tells where they start.

![Bars that lead from the total of the source period to the total of the target period.](docs/screenshots/diff-waterfall.png)

#### File-based comparison

You can also compare two files that you [saved](#use-saved-data) earlier:

```bash
azure-cost accumulatedCost -o json > old.json
azure-cost accumulatedCost -o json > new.json
azure-cost diff --compare-from old.json --compare-to new.json
```

The files already contain the result of the query, so `-t`, `--from`, `--to`, `--filter` and `--metric` give an error here. Use them when you create the files.

Costs in different currencies give an error (exit code -1), as the tool cannot compare them. Use `--useUSD` to compare them in dollars.

> In `diff -o json`, the amounts are changes: positive when the costs went up. New and removed items are included. `cost` only has days that are in both periods, so it is usually empty.

### Regions

Lists the Azure regions, with location, compliance and sustainability information. It needs no login.

```bash
azure-cost regions
```

### What-if scenarios

`what-if region` compares the costs of your virtual machines with the prices in other regions, including savings plans of 1 and 3 years:

```bash
azure-cost what-if region
```

For each virtual machine it lists the current costs, and per region the retail price, the costs for the same use, and the difference. A virtual machine that had several sizes in the period is listed once for each size. The CSV output then has the extra columns `Meter` and `Currency`, as it also does when there are several currencies.

`what-if devtest` compares them with the prices of a Dev/Test subscription:

```bash
azure-cost what-if devtest
```

The period is the first day of the previous month until today. Use `--from` and `--to` for another one; `-t` is not supported.

Both use the `usageDetails` API, which returns other data than the API for the other commands.

### Threshold checks

These commands check the costs and can stop a pipeline.

```bash
azure-cost threshold service-spike --percentage 50
```

![Result of the check: a spike for the service Log Analytics, above the threshold of 50 percent.](docs/screenshots/threshold.png)

| Command | Compares | Period |
|---------|----------|--------|
| `daily-change` | Today with yesterday | Always today and yesterday (UTC), other dates give an error |
| `forecast-deviation` | The costs with the forecast of Azure | `--timeframe`, or `--from` and `--to` |
| `service-spike` | Each service with the period of the same length before it | `--from` and `--to`. The default is the first day of the previous month until today. `--timeframe` is ignored. |
| `weekly-average` | The average per day with a fixed amount | Always the last 7 days (UTC), other dates give an error |

| Option | Description |
|--------|-------------|
| `--percentage` | The highest increase in percent, such as `20`. Not for `weekly-average`. |
| `--fixed-amount` | The highest increase as an amount. For `weekly-average`, the highest average per day. |
| `--fail-on-threshold` | Exit with code 1 when the threshold is exceeded. Without it, the exit code is 0. |

`forecast-deviation` gives an error (exit code -1) when there are costs or credits, but Azure returns no forecast. That happens for a period in the past, or when there is too little usage to base a forecast on. When the request for the forecast fails, such as without access, the exit code is also -1 and the error shows the status and the message of Azure. With `--useUSD`, the same happens when Azure returns the forecast only in the billing currency.

Give at least one of `--percentage` and `--fixed-amount`. With both, one of them is enough to trigger. Only higher costs count: a decrease never exceeds the threshold. When the amount before is a credit, the percentage is relative to the size of that credit: from -50 to 100 is +300%.

The output has the change and the limit (in JSON `ActualValue` and `ThresholdValue`, with `%` or the currency in `Unit`). With both options, these are percentages, unless only the amount triggered. The message always has both.

Costs in different currencies give an error (exit code -1), as they cannot be added. Use `--useUSD` to check them in dollars.

```bash
azure-cost threshold daily-change --percentage 20 --fail-on-threshold
azure-cost threshold forecast-deviation --percentage 15 --fail-on-threshold
azure-cost threshold service-spike --fixed-amount 200 --from 2026-12-01 --to 2026-12-25 -o json
azure-cost threshold weekly-average --fixed-amount 100 -o text
```

The last command gives:

```text
Threshold Check [weekly-average]: EXCEEDED
  Weekly average daily cost exceeds threshold: average=158.63 EUR/day (total=1,110.40 EUR over 7 days), threshold=100.00
  Actual value: 158.63
  Threshold: 100.00
```

> `daily-change` and `weekly-average` include days that are usually [incomplete](#incomplete-days), so they can miss an increase.

## Charts

Select a chart with `--chart`. It only changes the console output.

| Command | Charts |
|---------|--------|
| [`accumulatedCost`](#accumulated-cost) | `breakdown` (default), `treemap`, `cumulative` |
| [`dailyCosts`](#daily-costs) | `bars` (default), `calendar`, `heatmap`, `sparkline` |
| [`costByResource`](#cost-by-resource) | `table` (default), `treemap`, `pareto` |
| [`diff`](#diff) | `table` (default), `waterfall`, `treemap` |
| [`budgets`](#budgets) | `table` (default), `gauge` |
| [`detectAnomalies`](#detect-anomalies) | `bars` (default), `sparkline` |

Terminals without colors, and output to a file, use characters instead of shades.

## Output formats

Select a format with `-o`. All commands support all formats.

| Format | Use |
|--------|-----|
| `Console` | Tables and charts in the terminal (default) |
| `Json` | Scripts, and [saved data](#use-saved-data) |
| `JsonC` | JSON with colors, to read in the terminal |
| `Csv` | Excel and other tools |
| `Markdown` | Reports, such as a GitHub job summary |
| `Text` | Mail and logs |

### Json / JsonC

```bash
azure-cost accumulatedCost -o json > costs.json
```

Shortened to one item per list:

```json
{
  "totals": {
    "todaysCost": 137.5762,
    "yesterdayCost": 134.4822,
    "lastSevenDaysCost": 1110.3972,
    "lastThirtyDaysCost": 3986.6586999999995,
    "totalCostInTimeframe": 3986.6586999999995,
    "anchorDate": "2026-12-15"
  },
  "cost": [
    { "Date": "2026-12-01", "Cost": 147.8198, "Currency": "EUR", "CostUsd": 172.9492 }
  ],
  "forecastedCosts": [
    { "Date": "2026-12-31", "Cost": 163.6808, "Currency": "EUR", "CostUsd": 191.5065 }
  ],
  "forecastHasCostUsd": true,
  "byServiceNames": [
    { "ServiceName": "Virtual Machines", "Cost": 847.5451, "Currency": "EUR", "CostUsd": 991.6278 }
  ],
  "ByLocation": [
    { "Location": "West Europe", "Cost": 2705.4842, "Currency": "EUR", "CostUsd": 3165.4165 }
  ],
  "ByResourceGroup": [
    { "ResourceGroup": "rg-webshop-prod", "Cost": 1400.7289, "Currency": "EUR", "CostUsd": 1638.8528 }
  ],
  "BySubscription": null,
  "subscription": { "subscriptionId": "11111111-2222-3333-4444-555555555555", "displayName": "Contoso Demo" },
  "query": { "timeframe": "BillingMonthToDate", "metric": "ActualCost" },
  "budgets": null
}
```

Other commands return a list. For example, the total per day with [jq](https://jqlang.org):

```bash
azure-cost dailyCosts -o json --quiet | jq -r '.[] | [.Date, ([.Items[].Cost] | add)] | @tsv'
```

### Csv

```bash
azure-cost accumulatedCost -o csv --csv-culture en-US > costs.csv
```

```csv
Date,Cost,CostUsd,Currency
12/1/2026,147.81980000,172.94920000,EUR
12/2/2026,149.81060000,175.27840000,EUR
```

Numbers, dates and the separator follow the culture of your system. Set another one with `--csv-culture`: `en-US` gives decimal points and commas between fields, `de-DE` gives decimal commas and semicolons. Use `--skipHeader` when you append more runs to one file, and the same culture for each run.

### Markdown

The output has tables and [Mermaid](https://mermaid.js.org) charts.

```bash
azure-cost accumulatedCost -o markdown > costs.md
```

Part of the output:

```markdown
## Totals

|Period|Amount|
|---|---:|
|Today|137.58 EUR|
|Yesterday|134.48 EUR|
|Last 7 days|1,110.40 EUR|
|Last 30 days|3,986.66 EUR|
|Total cost in timeframe|3,986.66 EUR|
```

### Text

```bash
azure-cost costByResource --exclude-meter-details --top 3 -o text
```

```text
Azure Cost Overview for 11111111-2222-3333-4444-555555555555 by resource

aks-platform-prod 	 microsoft.containerservice/managedclusters 	 West Europe 	 rg-platform-prod 	 684.16 EUR
sqldb-webshop-prod 	 microsoft.sql/servers/databases 	 West Europe 	 rg-webshop-prod 	 551.30 EUR
dbw-sales-prod 	 microsoft.databricks/workspaces 	 North Europe 	 rg-data-prod 	 409.86 EUR

Showing top 3 of 22 resources (total cost: 3,986.66 EUR)
```

## Use saved data

Azure [limits the number of requests](#waiting-and-retries). Save the JSON output once, and use it as often as you like. This is fast and does not call Azure:

```bash
azure-cost accumulatedCost -o json > costs.json

azure-cost accumulatedCost --input costs.json --chart treemap
azure-cost accumulatedCost --input costs.json -o markdown > costs.md
cat costs.json | azure-cost accumulatedCost --input -
```

| Command | Reads the JSON output of |
|---------|--------------------------|
| `accumulatedCost`, `dailyCosts`, `costByResource`, `budgets` | The same command |
| `detectAnomalies` | `dailyCosts` |
| `costByTag`, `allocationCoverage` | `costByResource`, made without `--exclude-meter-details` |
| `diff` | `accumulatedCost`, twice, with [`--compare-from` and `--compare-to`](#file-based-comparison) |

```bash
azure-cost dailyCosts -o json > daily.json
azure-cost detectAnomalies --input daily.json

azure-cost costByResource -o json > resources.json
azure-cost costByTag --input resources.json --tag owner
```

- Options for the request, such as the scope, the period, `--filter`, `--metric` and `--dimension`, belong in the first call. With `--input` they give an error.
- Do not use `--query`, `--top` or `--exclude-meter-details` for a file that you want to use again, as they leave out data.
- To see the budget in `--chart cumulative` later, also add `--chart cumulative` when you create the file.
- "Today", "Yesterday", "Last 7 days" and "Last 30 days" count from `totals.anchorDate` in the file, so they stay the same when you read the file later. For files of earlier versions, which do not have it, they count from the last day with costs.
- `accumulatedCost -o json` gives an error when there are [costs in different currencies](#different-currencies). Add `--useUSD`, also when you read the file.
- With `--useUSD`, the forecast is left out for files from earlier versions, as these do not have it in dollars. A message on stderr tells you so.
- The `threshold` commands do not support `--input`. To check a total, use `accumulatedCost --input costs.json --fail-if-over 500`.

> The files contain subscription IDs and names, and names of resources. The output of `budgets` also contains the e-mail addresses that get the notifications. Take care where you store them.

## Different currencies

A billing account or a saved file can have costs in more than one currency. The tool never adds or compares these, so output that needs a total or a ranking gives an error (exit code -1) and writes nothing to stdout:

```text
Error: The costs are in different currencies (EUR, USD) and cannot be added. Use --useUSD to show them in US dollars.
```

| Output | Costs in different currencies |
|--------|-------------------------------|
| Console, text and Markdown of `accumulatedCost`, `dailyCosts`, `costByResource` and `costByTag` | Error |
| JSON of `accumulatedCost`, which has totals | Error |
| JSON and CSV of `dailyCosts`, `costByResource` and `costByTag`, and CSV of `accumulatedCost` | A row per currency. `costByResource` gives an error with `--top`. |
| `diff`, `threshold`, `allocationCoverage` and `--fail-if-over` | Error |
| `detectAnomalies` | Looks at each currency separately, and names it |
| `what-if devtest` | A total per currency |
| `budgets` | No percentage for a forecast in another currency than the spending |

With `--useUSD`, all commands that show costs work, as Azure also returns the amounts in dollars. Rows without costs, and costs that the output does not show, do not count as another currency.

## Incomplete days

Azure needs time to process costs. **The costs of today and yesterday are almost always too low**, and older days can still change. According to [Microsoft](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/understand-cost-mgt-data#cost-and-usage-data-updates-and-retention), usage is typically available within 8 to 24 hours for Enterprise Agreements and Microsoft Customer Agreements, and it can take up to 72 hours for pay-as-you-go subscriptions. Services also send their usage at different times. Costs are estimates until the billing period is closed.

You notice this in:

- "Today" and "Yesterday" in `accumulatedCost`, and the last days of every daily chart. A sparkline that drops at the end does not mean that you spend less.
- `threshold daily-change`, which compares an incomplete day with another one.
- `threshold weekly-average`, as the average includes today.
- `detectAnomalies`. It waits two days before it reports removed costs (`--ingestion-lag-days`). Use a higher number if you still get false reports.

For numbers that you can compare, end the period at least two days ago:

```bash
azure-cost dailyCosts --from 2026-12-01 --to 2026-12-25
```

## CI/CD Cost Gates

`--fail-if-over <amount>` gives exit code 1 when the total costs of the period are higher than the amount. It works for `accumulatedCost`, `costByResource`, `costByTag`, `allocationCoverage` and `dailyCosts`, also with `--input`. Other commands give an error. The output is written first, so a file is still complete. The message goes to stderr:

```text
Cost threshold exceeded: 3,986.66 EUR > 500.00 EUR
```

[Costs in different currencies](#different-currencies) cannot be added, so the tool gives an error (exit code -1), and not 0 or 1. Use `--useUSD` to check the total in dollars. Lists in JSON and CSV are still written before the error.

To check changes instead of totals, use the [`threshold` commands](#threshold-checks) with `--fail-on-threshold`. To check tag coverage, use [`allocationCoverage`](#allocation-coverage) with `--min-coverage` and `--fail-on-threshold`.

| Exit code | Meaning |
|-----------|---------|
| 0 | OK |
| 1 | The costs are over the limit (`--fail-if-over` or `--fail-on-threshold`) |
| -1 | An error. Linux and macOS shells show this as 255. |

### GitHub Actions

This workflow puts the costs in the job summary, and fails when they are over 500. This repository has a [similar workflow](https://github.com/mivano/azure-cost-cli/actions/workflows/create-markdown.yml).

```yaml
name: Azure costs

on:
  workflow_dispatch:
  schedule:
    - cron: '0 6 * * *'

permissions:
  id-token: write # To sign in to Azure without a secret

jobs:
  costs:
    runs-on: ubuntu-latest
    steps:
      - name: Azure login
        uses: azure/login@v3
        with:
          client-id: ${{ secrets.AZURE_CLIENT_ID }}
          tenant-id: ${{ secrets.AZURE_TENANT_ID }}
          subscription-id: ${{ secrets.AZURE_SUBSCRIPTION_ID }}

      - name: Set up .NET
        uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 10.0.x

      - name: Install Azure Cost CLI
        run: dotnet tool install --global azure-cost-cli

      - name: Get the costs
        run: azure-cost accumulatedCost -o json > costs.json

      - name: Write the summary
        run: azure-cost accumulatedCost --input costs.json -o markdown >> "$GITHUB_STEP_SUMMARY"

      - name: Check the costs
        run: azure-cost accumulatedCost --input costs.json -o text --fail-if-over 500
```

The application needs a federated credential for the repository and the [role](#authentication) to read costs. Use `continue-on-error: true` on the last step to only get a warning. In a public repository, everyone can read the job summary and the log.

## Configuration file

Put defaults in a JSON file, so you do not have to repeat options. Options on the command line win.

| Location | Use |
|----------|-----|
| `~/.azure-cost-cli.json` | Your own defaults |
| `.azure-cost-cli.json` in the current directory | Defaults for a project, which win from your own |
| The path in the environment variable `AZURE_COST_CLI_CONFIG` | Used instead of both files |

These are all the keys. Each one is optional:

```json
{
  "subscription": "00000000-0000-0000-0000-000000000000",
  "output": "Text",
  "timeframe": "MonthToDate",
  "useUSD": false,
  "metric": "ActualCost",
  "othersCutoff": 10
}
```

A file that is not valid JSON is ignored without a message.

## Iterate over multiple subscriptions

The tool reads one scope at a time. A billing account (`-b`) covers more subscriptions. Or use a loop:

```bash
az account list --query "[].id" -o tsv | while read -r id; do
    azure-cost accumulatedCost -o markdown -s "$id"
done
```

```powershell
az account list --query "[].id" -o tsv | ForEach-Object {
    azure-cost accumulatedCost -o markdown -s $_
}
```

This script by [@EEN421](https://github.com/EEN421) writes the costs by resource of all subscriptions to one CSV file. Only the first run writes the header:

```powershell
# Connect to Azure
Connect-AzAccount -UseDeviceAuthentication -Tenant 00000000-0000-0000-0000-000000000000

# Pull list of subscriptions
$ids = Get-AzSubscription -TenantId 00000000-0000-0000-0000-000000000000 | Select-Object id,name
$firstid = $ids | Select-Object -first 1
$remainingids = $ids | Select-Object -skip 1

# Create CSV for first subscription with header
$firstoutput = azure-cost costByResource -s $firstid.id --from 2026-11-01 --to 2026-11-30 -o csv
Add-Content ".\report.csv" $firstoutput

# Loop through remaining subscriptions and append to CSV
Foreach ($id in $remainingids) {
    $output = azure-cost costByResource -s $id.id --from 2026-11-01 --to 2026-11-30 -o csv --skipHeader
    Add-Content ".\report.csv" $output
}
```

## Troubleshooting

### Error handling

Errors go to stderr, and the exit code is -1 (255 in Linux and macOS shells). So you can save the output and the errors separately:

```bash
azure-cost accumulatedCost -o markdown > costs.md 2> error.log
```

| Problem | What to do |
|---------|------------|
| No Azure sign-in found | Run `az login`. |
| 401, sign-in not accepted | Run `az login --tenant <tenant>` with the tenant of the subscription. |
| 403, no access | Ask for the Cost Management Reader or Reader role on the scope. A message that viewing costs is turned off needs the billing administrator. |
| 404, not found | Check the subscription, resource group or billing account. |
| 400, request not accepted | Read the text after "Azure says". Also check that the subscription type is [supported](#authentication). |
| 429, too many requests | Wait as long as the message says, see [below](#waiting-and-retries). |
| Azure did not answer in time | Use a shorter period, or a higher `--httpTimeout` (seconds, default 100). |
| Connection failed | Check your network, VPN, proxy and certificates. |
| A code that starts with `AADSTS` | A sign-in problem. Often, `az login` solves it. For an application, check its ID and secret. Conditional access policies need your administrator. Look up other codes at `https://login.microsoftonline.com/error?code=<number>`. |
| Unknown option | Check the spelling, and see `--help` of the command. |
| An option needs a value | In a script, check that the variable is set. An empty limit, date or scope is an error, as the check or query would be another one than you asked for. |
| An option cannot be used with a command, or has no effect after `--` | Remove the option, as it would change nothing. |
| Something else | Run the command again with `--debug` for the full error. Remove IDs and names before you share it. |

### Waiting and retries

Azure limits the requests for costs per tenant. Microsoft [counts them in query processing units](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/manage-automation#query-api-query-processing-units): one unit for each month of data in a request, with at most 12 units per 10 seconds, 60 per minute and 600 per hour. Microsoft can change these numbers.

When the limit is reached, the tool waits as long as Azure asks, up to 5 minutes per request. It tells so in the status line or on stderr. `--httpTimeout` limits a single attempt and does not include this waiting. To wait less:

- [Save the JSON output](#use-saved-data) and use it again. This helps the most.
- Use a shorter period.
- Do not run the tool too often. Azure refreshes the data every four hours, and Microsoft [recommends one request per day](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/manage-automation#data-latency-and-rate-limits) for the same data.

### Different numbers than in the Azure portal

Check that both show the same:

- **Scope**, such as the subscription or the billing account.
- **Period.** The default here is the billing month, which can start on another day than the first.
- **Actual or amortized costs** (`--metric`). Their [totals differ](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/customize-cost-analysis-views#switch-between-actual-and-amortized-cost) when you have reservations or savings plans.
- **Currency** (`--useUSD`).
- **Moment.** Recent days are [incomplete](#incomplete-days), and a saved file does not change.

An invoice can also differ, as Cost Management [does not include](https://learn.microsoft.com/en-us/azure/cost-management-billing/costs/understand-cost-mgt-data#costs-included-in-cost-management) taxes, credits and support charges.

## How it works

The tool asks the Azure Cost Management API for the costs. `accumulatedCost` and `diff` combine the questions for services, locations and resource groups in fewer requests for subscriptions and resource groups. Billing scopes need separate requests.

It only reads data and changes nothing in Azure. The code of this tool contains no telemetry. It connects to:

| Host | For |
|------|-----|
| `management.azure.com` | Costs, budgets and the name of the subscription |
| Microsoft Entra ID, such as `login.microsoftonline.com` | Signing in, through the Azure CLI or the Azure Identity library |
| `prices.azure.com` | Prices, only for `what-if` |
| `datacenters.microsoft.com` | Only for `regions` |

With `--demo` and `--input` it does not connect to Azure.

### Is there cost involved?

The tool is free. We know of no charge for the requests. Microsoft [says so](https://learn.microsoft.com/en-us/azure/cost-management-billing/automate/automation-faq#am-i-charged-for-using-the-cost-details-api) for the related Cost Details API.

## Use with AI agents

The tool itself has no AI features. This repository does have a [skill file](skills/azure-cost-cli/SKILL.md) that tells AI agents how to use the tool: which command answers which question, how to save data, and which mistakes to avoid. It follows the [Agent Skills](https://agentskills.io) format.

Copy the folder `skills/azure-cost-cli` to the skills folder of your agent. For example, `~/.claude/skills/` for Claude Code, or `.github/skills/` in a repository for GitHub Copilot. The GitHub CLI can also install it. This feature is in preview:

```bash
gh skill install mivano/azure-cost-cli azure-cost-cli
```

An agent that uses the tool can read your costs and the names of your resources, with your Azure login. Check that this is allowed in your organization.

## Let's Connect!

I appreciate every star ⭐ that my projects receive. For questions, suggestions or contributions, open an issue or a pull request. You can also reach me on [LinkedIn](https://www.linkedin.com/in/michielvanoudheusden/). To work on the code, start with [AGENTS.md](AGENTS.md). The pictures on this page are made with [docs/screenshots/make.py](docs/screenshots/make.py).

The license is [Apache 2.0](LICENSE).

![Alt](https://repobeats.axiom.co/api/embed/a5c7b68fe50da70986f5cb386be13c0e496f9e15.svg "Repobeats analytics image")
