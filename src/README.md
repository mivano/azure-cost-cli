# Azure Cost CLI

A command line tool that shows the costs of your Azure subscription, resource group or billing account. It uses the Azure Cost Management API. It shows costs per service, location, resource, tag and day, compares periods, finds anomalies, and lists budgets. The output is text and charts in the console, or JSON, CSV, Markdown or plain text to use in scripts and pipelines.

![Overview of the accumulated costs, with invented data](https://raw.githubusercontent.com/mivano/azure-cost-cli/main/screenshot.png)

## Installation

You need the .NET 10 runtime or newer. .NET 8 is no longer supported.

```bash
dotnet tool install --global azure-cost-cli
```

Upgrade to the latest version:

```bash
dotnet tool update --global azure-cost-cli
```

## Usage

Try it with invented data. This needs no Azure subscription:

```bash
azure-cost --demo
azure-cost dailyCosts --demo --dimension ServiceName
azure-cost diff --demo --chart treemap
```

Use your own costs. You need the Cost Management Reader or Reader role:

```bash
az login
azure-cost
azure-cost costByResource --top 10
```

Save the data and use it again, without waiting for Azure:

```bash
azure-cost accumulatedCost -o json > costs.json
azure-cost accumulatedCost --input costs.json --chart treemap
```

See all commands and options:

```bash
azure-cost --help
```

> The costs of today and yesterday are usually incomplete, as Azure needs time to process them.

The [documentation on GitHub](https://github.com/mivano/azure-cost-cli#readme) describes all commands, charts, output formats and checks for pipelines.
