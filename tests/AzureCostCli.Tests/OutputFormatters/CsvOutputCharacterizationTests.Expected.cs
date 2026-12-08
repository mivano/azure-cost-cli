using System.Globalization;

namespace AzureCostCli.Tests.OutputFormatters;

// Generated from the output of CsvHelper 33.1.0 (the last release before the 34 redesign) and kept
// verbatim: these strings ARE the CSV contract. Dates are written in the culture's default format,
// which comes from the ICU/NLS data of the machine, so they are tokens ({d:...} for a DateOnly,
// {dt:...} for a DateTime) that are filled in with the CSV culture of the test case. {cd:...} is a
// DateOnly in the current culture: records nested in collections are written with ToString().
public partial class CsvOutputCharacterizationTests
{
    private static string Expected(string scenario, string cultureMode, CultureInfo culture, CultureInfo current)
    {
        var template = Golden[$"{scenario}__{cultureMode}"];
        return DateToken().Replace(template, m => m.Groups["kind"].Value switch
        {
            "dt" => DateTime.ParseExact(m.Groups["value"].Value, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
                .ToString(culture),
            "d" => DateOnly.ParseExact(m.Groups["value"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString(culture),
            _ => DateOnly.ParseExact(m.Groups["value"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString(current),
        });
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{(?<kind>dt|d|cd):(?<value>[0-9T:-]+)\}")]
    private static partial System.Text.RegularExpressions.Regex DateToken();

    private static readonly Dictionary<string, string> Golden = new()
    {
        ["AccumulatedCost-Empty__en-US"] =
            "",
        ["AccumulatedCost-Empty__invariant-override"] =
            "",
        ["AccumulatedCost-Empty__multi-char-separator"] =
            "",
        ["AccumulatedCost-Empty__nl-NL-current"] =
            "",
        ["AccumulatedCost-Empty__nl-NL-override"] =
            "",
        ["AccumulatedCost-Empty__non-ascii-separator"] =
            "",
        ["AccumulatedCost-SkipHeader__en-US"] =
            "{d:2024-01-01},1234.56789123,0.10000000,USD\r\n"
            + "{d:2024-01-31},-0.50000000,1234567.89100000,USD\r\n"
            + "{d:2024-02-29},0.00000000,0.00000001,EUR\r\n",
        ["AccumulatedCost-SkipHeader__invariant-override"] =
            "{d:2024-01-01},1234.56789123,0.10000000,USD\r\n"
            + "{d:2024-01-31},-0.50000000,1234567.89100000,USD\r\n"
            + "{d:2024-02-29},0.00000000,0.00000001,EUR\r\n",
        ["AccumulatedCost-SkipHeader__multi-char-separator"] =
            "{d:2024-01-01}||1234.56789123||0.10000000||USD\r\n"
            + "{d:2024-01-31}||-0.50000000||1234567.89100000||USD\r\n"
            + "{d:2024-02-29}||0.00000000||0.00000001||EUR\r\n",
        ["AccumulatedCost-SkipHeader__nl-NL-current"] =
            "{d:2024-01-01};1234,56789123;0,10000000;USD\r\n"
            + "{d:2024-01-31};-0,50000000;1234567,89100000;USD\r\n"
            + "{d:2024-02-29};0,00000000;0,00000001;EUR\r\n",
        ["AccumulatedCost-SkipHeader__nl-NL-override"] =
            "{d:2024-01-01};1234,56789123;0,10000000;USD\r\n"
            + "{d:2024-01-31};-0,50000000;1234567,89100000;USD\r\n"
            + "{d:2024-02-29};0,00000000;0,00000001;EUR\r\n",
        ["AccumulatedCost-SkipHeader__non-ascii-separator"] =
            "{d:2024-01-01}\u061B1234.56789123\u061B0.10000000\u061BUSD\r\n"
            + "{d:2024-01-31}\u061B-0.50000000\u061B1234567.89100000\u061BUSD\r\n"
            + "{d:2024-02-29}\u061B0.00000000\u061B0.00000001\u061BEUR\r\n",
        ["AccumulatedCost__en-US"] =
            "Date,Cost,CostUsd,Currency\r\n"
            + "{d:2024-01-01},1234.56789123,0.10000000,caf\u00E9 \u20AC\r\n"
            + "{d:2024-01-31},-0.50000000,1234567.89100000,USD\r\n"
            + "{d:2024-02-29},0.00000000,0.00000001,EUR\r\n",
        ["AccumulatedCost__invariant-override"] =
            "Date,Cost,CostUsd,Currency\r\n"
            + "{d:2024-01-01},1234.56789123,0.10000000,caf\u00E9 \u20AC\r\n"
            + "{d:2024-01-31},-0.50000000,1234567.89100000,USD\r\n"
            + "{d:2024-02-29},0.00000000,0.00000001,EUR\r\n",
        ["AccumulatedCost__multi-char-separator"] =
            "Date||Cost||CostUsd||Currency\r\n"
            + "{d:2024-01-01}||1234.56789123||0.10000000||caf\u00E9 \u20AC\r\n"
            + "{d:2024-01-31}||-0.50000000||1234567.89100000||USD\r\n"
            + "{d:2024-02-29}||0.00000000||0.00000001||EUR\r\n",
        ["AccumulatedCost__nl-NL-current"] =
            "Date;Cost;CostUsd;Currency\r\n"
            + "{d:2024-01-01};1234,56789123;0,10000000;caf\u00E9 \u20AC\r\n"
            + "{d:2024-01-31};-0,50000000;1234567,89100000;USD\r\n"
            + "{d:2024-02-29};0,00000000;0,00000001;EUR\r\n",
        ["AccumulatedCost__nl-NL-override"] =
            "Date;Cost;CostUsd;Currency\r\n"
            + "{d:2024-01-01};1234,56789123;0,10000000;caf\u00E9 \u20AC\r\n"
            + "{d:2024-01-31};-0,50000000;1234567,89100000;USD\r\n"
            + "{d:2024-02-29};0,00000000;0,00000001;EUR\r\n",
        ["AccumulatedCost__non-ascii-separator"] =
            "Date\u061BCost\u061BCostUsd\u061BCurrency\r\n"
            + "{d:2024-01-01}\u061B1234.56789123\u061B0.10000000\u061Bcaf\u00E9 \u20AC\r\n"
            + "{d:2024-01-31}\u061B-0.50000000\u061B1234567.89100000\u061BUSD\r\n"
            + "{d:2024-02-29}\u061B0.00000000\u061B0.00000001\u061BEUR\r\n",
        ["Anomalies-SkipHeader__en-US"] =
            "\"a,b\",{d:2024-05-06},\"say \"\"hi\"\"\",42.42420000,SignificantChange,\"CostDailyItem { Date = {cd:2024-03-01}, Name = a,b, Cost = 12.5, CostUsd = 13.75, Currency = EUR, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\",\"CostDailyItem { Date = {cd:2024-03-02}, Name =  lead, Cost = 1234567.891, CostUsd = 0, Currency = USD, Tags =  }\",\"CostDailyItem { Date = {cd:2024-12-31}, Name = line1\n"
            + "line2, Cost = -1, CostUsd = -1.1, Currency = USD, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\"\r\n"
            + "Storage,{d:2024-05-07},New cost,-3.00000000,NewCost\r\n",
        ["Anomalies-SkipHeader__invariant-override"] =
            "\"a,b\",{d:2024-05-06},\"say \"\"hi\"\"\",42.42420000,SignificantChange,\"CostDailyItem { Date = {cd:2024-03-01}, Name = a,b, Cost = 12,5, CostUsd = 13,75, Currency = EUR, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\",\"CostDailyItem { Date = {cd:2024-03-02}, Name =  lead, Cost = 1234567,891, CostUsd = 0, Currency = USD, Tags =  }\",\"CostDailyItem { Date = {cd:2024-12-31}, Name = line1\n"
            + "line2, Cost = -1, CostUsd = -1,1, Currency = USD, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\"\r\n"
            + "Storage,{d:2024-05-07},New cost,-3.00000000,NewCost\r\n",
        ["Anomalies-SkipHeader__multi-char-separator"] =
            "a,b||{d:2024-05-06}||\"say \"\"hi\"\"\"||42.42420000||SignificantChange||CostDailyItem { Date = {cd:2024-03-01}, Name = a,b, Cost = 12.5, CostUsd = 13.75, Currency = EUR, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }||CostDailyItem { Date = {cd:2024-03-02}, Name =  lead, Cost = 1234567.891, CostUsd = 0, Currency = USD, Tags =  }||\"CostDailyItem { Date = {cd:2024-12-31}, Name = line1\n"
            + "line2, Cost = -1, CostUsd = -1.1, Currency = USD, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\"\r\n"
            + "Storage||{d:2024-05-07}||New cost||-3.00000000||NewCost\r\n",
        ["Anomalies-SkipHeader__nl-NL-current"] =
            "a,b;{d:2024-05-06};\"say \"\"hi\"\"\";42,42420000;SignificantChange;CostDailyItem { Date = {cd:2024-03-01}, Name = a,b, Cost = 12,5, CostUsd = 13,75, Currency = EUR, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] };CostDailyItem { Date = {cd:2024-03-02}, Name =  lead, Cost = 1234567,891, CostUsd = 0, Currency = USD, Tags =  };\"CostDailyItem { Date = {cd:2024-12-31}, Name = line1\n"
            + "line2, Cost = -1, CostUsd = -1,1, Currency = USD, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\"\r\n"
            + "Storage;{d:2024-05-07};New cost;-3,00000000;NewCost\r\n",
        ["Anomalies-SkipHeader__nl-NL-override"] =
            "a,b;{d:2024-05-06};\"say \"\"hi\"\"\";42,42420000;SignificantChange;CostDailyItem { Date = {cd:2024-03-01}, Name = a,b, Cost = 12.5, CostUsd = 13.75, Currency = EUR, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] };CostDailyItem { Date = {cd:2024-03-02}, Name =  lead, Cost = 1234567.891, CostUsd = 0, Currency = USD, Tags =  };\"CostDailyItem { Date = {cd:2024-12-31}, Name = line1\n"
            + "line2, Cost = -1, CostUsd = -1.1, Currency = USD, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\"\r\n"
            + "Storage;{d:2024-05-07};New cost;-3,00000000;NewCost\r\n",
        ["Anomalies-SkipHeader__non-ascii-separator"] =
            "a,b\u061B{d:2024-05-06}\u061B\"say \"\"hi\"\"\"\u061B42.42420000\u061BSignificantChange\u061BCostDailyItem { Date = {cd:2024-03-01}, Name = a,b, Cost = 12.5, CostUsd = 13.75, Currency = EUR, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\u061BCostDailyItem { Date = {cd:2024-03-02}, Name =  lead, Cost = 1234567.891, CostUsd = 0, Currency = USD, Tags =  }\u061B\"CostDailyItem { Date = {cd:2024-12-31}, Name = line1\n"
            + "line2, Cost = -1, CostUsd = -1.1, Currency = USD, Tags = System.Collections.Generic.Dictionary`2[System.String,System.String] }\"\r\n"
            + "Storage\u061B{d:2024-05-07}\u061BNew cost\u061B-3.00000000\u061BNewCost\r\n",
        ["Anomalies__en-US"] =
            "Name,DetectionDate,Message,CostDifference,AnomalyType\r\n"
            + "\"a,b\",{d:2024-05-06},\"say \"\"hi\"\"\",42.42420000,SignificantChange\r\n"
            + "Storage,{d:2024-05-07},New cost,-3.00000000,NewCost\r\n",
        ["Anomalies__invariant-override"] =
            "Name,DetectionDate,Message,CostDifference,AnomalyType\r\n"
            + "\"a,b\",{d:2024-05-06},\"say \"\"hi\"\"\",42.42420000,SignificantChange\r\n"
            + "Storage,{d:2024-05-07},New cost,-3.00000000,NewCost\r\n",
        ["Anomalies__multi-char-separator"] =
            "Name||DetectionDate||Message||CostDifference||AnomalyType\r\n"
            + "a,b||{d:2024-05-06}||\"say \"\"hi\"\"\"||42.42420000||SignificantChange\r\n"
            + "Storage||{d:2024-05-07}||New cost||-3.00000000||NewCost\r\n",
        ["Anomalies__nl-NL-current"] =
            "Name;DetectionDate;Message;CostDifference;AnomalyType\r\n"
            + "a,b;{d:2024-05-06};\"say \"\"hi\"\"\";42,42420000;SignificantChange\r\n"
            + "Storage;{d:2024-05-07};New cost;-3,00000000;NewCost\r\n",
        ["Anomalies__nl-NL-override"] =
            "Name;DetectionDate;Message;CostDifference;AnomalyType\r\n"
            + "a,b;{d:2024-05-06};\"say \"\"hi\"\"\";42,42420000;SignificantChange\r\n"
            + "Storage;{d:2024-05-07};New cost;-3,00000000;NewCost\r\n",
        ["Anomalies__non-ascii-separator"] =
            "Name\u061BDetectionDate\u061BMessage\u061BCostDifference\u061BAnomalyType\r\n"
            + "a,b\u061B{d:2024-05-06}\u061B\"say \"\"hi\"\"\"\u061B42.42420000\u061BSignificantChange\r\n"
            + "Storage\u061B{d:2024-05-07}\u061BNew cost\u061B-3.00000000\u061BNewCost\r\n",
        ["Budgets-Empty__en-US"] =
            "",
        ["Budgets-Empty__invariant-override"] =
            "",
        ["Budgets-Empty__multi-char-separator"] =
            "",
        ["Budgets-Empty__nl-NL-current"] =
            "",
        ["Budgets-Empty__nl-NL-override"] =
            "",
        ["Budgets-Empty__non-ascii-separator"] =
            "",
        ["Budgets__en-US"] =
            "Name,Id,Amount,TimeGrain,StartDate,EndDate,CurrentSpendAmount,CurrentSpendCurrency,CurrentSpendPercentage,ForecastAmount,ForecastCurrency,ForecastPercentage,Remaining,Status,NotificationCount\r\n"
            + "\"a,b\",/subscriptions/1/budgets/b1,1000.00000000,Monthly,{dt:2024-01-01T00:00:00},{dt:2024-12-31T13:45:30},250.50000000,EUR,25.00000000,1100.25000000,EUR,110.00000000,749.50000000,OK,1\r\n"
            + "\"say \"\"hi\"\"\",/b2,500.00000000,Annually,{dt:2024-01-01T00:00:00},{dt:2024-12-31T13:45:30},,,,,,,500.00000000,OK,0\r\n"
            + "zero,/b3,0.00000000,Quarterly,{dt:2024-01-01T00:00:00},{dt:2024-12-31T13:45:30},10.00000000,USD,,20.00000000,USD,,-10.00000000,OK,0\r\n",
        ["Budgets__invariant-override"] =
            "Name,Id,Amount,TimeGrain,StartDate,EndDate,CurrentSpendAmount,CurrentSpendCurrency,CurrentSpendPercentage,ForecastAmount,ForecastCurrency,ForecastPercentage,Remaining,Status,NotificationCount\r\n"
            + "\"a,b\",/subscriptions/1/budgets/b1,1000.00000000,Monthly,{dt:2024-01-01T00:00:00},{dt:2024-12-31T13:45:30},250.50000000,EUR,25.00000000,1100.25000000,EUR,110.00000000,749.50000000,OK,1\r\n"
            + "\"say \"\"hi\"\"\",/b2,500.00000000,Annually,{dt:2024-01-01T00:00:00},{dt:2024-12-31T13:45:30},,,,,,,500.00000000,OK,0\r\n"
            + "zero,/b3,0.00000000,Quarterly,{dt:2024-01-01T00:00:00},{dt:2024-12-31T13:45:30},10.00000000,USD,,20.00000000,USD,,-10.00000000,OK,0\r\n",
        ["Budgets__multi-char-separator"] =
            "Name||Id||Amount||TimeGrain||StartDate||EndDate||CurrentSpendAmount||CurrentSpendCurrency||CurrentSpendPercentage||ForecastAmount||ForecastCurrency||ForecastPercentage||Remaining||Status||NotificationCount\r\n"
            + "a,b||/subscriptions/1/budgets/b1||1000.00000000||Monthly||{dt:2024-01-01T00:00:00}||{dt:2024-12-31T13:45:30}||250.50000000||EUR||25.00000000||1100.25000000||EUR||110.00000000||749.50000000||OK||1\r\n"
            + "\"say \"\"hi\"\"\"||/b2||500.00000000||Annually||{dt:2024-01-01T00:00:00}||{dt:2024-12-31T13:45:30}||||||||||||||500.00000000||OK||0\r\n"
            + "zero||/b3||0.00000000||Quarterly||{dt:2024-01-01T00:00:00}||{dt:2024-12-31T13:45:30}||10.00000000||USD||||20.00000000||USD||||-10.00000000||OK||0\r\n",
        ["Budgets__nl-NL-current"] =
            "Name;Id;Amount;TimeGrain;StartDate;EndDate;CurrentSpendAmount;CurrentSpendCurrency;CurrentSpendPercentage;ForecastAmount;ForecastCurrency;ForecastPercentage;Remaining;Status;NotificationCount\r\n"
            + "a,b;/subscriptions/1/budgets/b1;1000,00000000;Monthly;{dt:2024-01-01T00:00:00};{dt:2024-12-31T13:45:30};250,50000000;EUR;25,00000000;1100,25000000;EUR;110,00000000;749,50000000;OK;1\r\n"
            + "\"say \"\"hi\"\"\";/b2;500,00000000;Annually;{dt:2024-01-01T00:00:00};{dt:2024-12-31T13:45:30};;;;;;;500,00000000;OK;0\r\n"
            + "zero;/b3;0,00000000;Quarterly;{dt:2024-01-01T00:00:00};{dt:2024-12-31T13:45:30};10,00000000;USD;;20,00000000;USD;;-10,00000000;OK;0\r\n",
        ["Budgets__nl-NL-override"] =
            "Name;Id;Amount;TimeGrain;StartDate;EndDate;CurrentSpendAmount;CurrentSpendCurrency;CurrentSpendPercentage;ForecastAmount;ForecastCurrency;ForecastPercentage;Remaining;Status;NotificationCount\r\n"
            + "a,b;/subscriptions/1/budgets/b1;1000,00000000;Monthly;{dt:2024-01-01T00:00:00};{dt:2024-12-31T13:45:30};250,50000000;EUR;25,00000000;1100,25000000;EUR;110,00000000;749,50000000;OK;1\r\n"
            + "\"say \"\"hi\"\"\";/b2;500,00000000;Annually;{dt:2024-01-01T00:00:00};{dt:2024-12-31T13:45:30};;;;;;;500,00000000;OK;0\r\n"
            + "zero;/b3;0,00000000;Quarterly;{dt:2024-01-01T00:00:00};{dt:2024-12-31T13:45:30};10,00000000;USD;;20,00000000;USD;;-10,00000000;OK;0\r\n",
        ["Budgets__non-ascii-separator"] =
            "Name\u061BId\u061BAmount\u061BTimeGrain\u061BStartDate\u061BEndDate\u061BCurrentSpendAmount\u061BCurrentSpendCurrency\u061BCurrentSpendPercentage\u061BForecastAmount\u061BForecastCurrency\u061BForecastPercentage\u061BRemaining\u061BStatus\u061BNotificationCount\r\n"
            + "a,b\u061B/subscriptions/1/budgets/b1\u061B1000.00000000\u061BMonthly\u061B{dt:2024-01-01T00:00:00}\u061B{dt:2024-12-31T13:45:30}\u061B250.50000000\u061BEUR\u061B25.00000000\u061B1100.25000000\u061BEUR\u061B110.00000000\u061B749.50000000\u061BOK\u061B1\r\n"
            + "\"say \"\"hi\"\"\"\u061B/b2\u061B500.00000000\u061BAnnually\u061B{dt:2024-01-01T00:00:00}\u061B{dt:2024-12-31T13:45:30}\u061B\u061B\u061B\u061B\u061B\u061B\u061B500.00000000\u061BOK\u061B0\r\n"
            + "zero\u061B/b3\u061B0.00000000\u061BQuarterly\u061B{dt:2024-01-01T00:00:00}\u061B{dt:2024-12-31T13:45:30}\u061B10.00000000\u061BUSD\u061B\u061B20.00000000\u061BUSD\u061B\u061B-10.00000000\u061BOK\u061B0\r\n",
        ["CostByResource-SkipHeader__en-US"] =
            "1234.56789123,0.10000000,\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,West Europe,Usage,a;b,Azure,\"say \"\"hi\"\"\",,\" lead\",\"env:prod;team:a,b;owner:x;y\",EUR\r\n",
        ["CostByResource-SkipHeader__invariant-override"] =
            "1234.56789123,0.10000000,\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,West Europe,Usage,a;b,Azure,\"say \"\"hi\"\"\",,\" lead\",\"env:prod;team:a,b;owner:x;y\",EUR\r\n",
        ["CostByResource-SkipHeader__multi-char-separator"] =
            "1234.56789123||0.10000000||/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1||Microsoft.Compute/virtualMachines||West Europe||Usage||a;b||Azure||\"say \"\"hi\"\"\"||||\" lead\"||env:prod;team:a,b;owner:x;y||EUR\r\n",
        ["CostByResource-SkipHeader__nl-NL-current"] =
            "1234,56789123;0,10000000;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;West Europe;Usage;\"a;b\";Azure;\"say \"\"hi\"\"\";;\" lead\";\"env:prod;team:a,b;owner:x;y\";EUR\r\n",
        ["CostByResource-SkipHeader__nl-NL-override"] =
            "1234,56789123;0,10000000;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;West Europe;Usage;\"a;b\";Azure;\"say \"\"hi\"\"\";;\" lead\";\"env:prod;team:a,b;owner:x;y\";EUR\r\n",
        ["CostByResource-SkipHeader__non-ascii-separator"] =
            "1234.56789123\u061B0.10000000\u061B/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\u061BMicrosoft.Compute/virtualMachines\u061BWest Europe\u061BUsage\u061Ba;b\u061BAzure\u061B\"say \"\"hi\"\"\"\u061B\u061B\" lead\"\u061Benv:prod;team:a,b;owner:x;y\u061BEUR\r\n",
        ["CostByResource__en-US"] =
            "Cost,CostUSD,ResourceId,ResourceType,ResourceLocation,ChargeType,ResourceGroupName,PublisherType,ServiceName,ServiceTier,Meter,Tags,Currency\r\n"
            + "1234.56789123,0.10000000,\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,West Europe,Usage,a;b,Azure,\"say \"\"hi\"\"\",,\" lead\",\"env:prod;team:a,b;owner:x;y\",EUR\r\n"
            + "0.00000000,-2.50000000,\"trail \",\ttab,=SUM(A1),\"line1\r\n"
            + "line2\",rg,Marketplace,,Premium,caf\u00E9 \u20AC,,USD\r\n",
        ["CostByResource__invariant-override"] =
            "Cost,CostUSD,ResourceId,ResourceType,ResourceLocation,ChargeType,ResourceGroupName,PublisherType,ServiceName,ServiceTier,Meter,Tags,Currency\r\n"
            + "1234.56789123,0.10000000,\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,West Europe,Usage,a;b,Azure,\"say \"\"hi\"\"\",,\" lead\",\"env:prod;team:a,b;owner:x;y\",EUR\r\n"
            + "0.00000000,-2.50000000,\"trail \",\ttab,=SUM(A1),\"line1\r\n"
            + "line2\",rg,Marketplace,,Premium,caf\u00E9 \u20AC,,USD\r\n",
        ["CostByResource__multi-char-separator"] =
            "Cost||CostUSD||ResourceId||ResourceType||ResourceLocation||ChargeType||ResourceGroupName||PublisherType||ServiceName||ServiceTier||Meter||Tags||Currency\r\n"
            + "1234.56789123||0.10000000||/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1||Microsoft.Compute/virtualMachines||West Europe||Usage||a;b||Azure||\"say \"\"hi\"\"\"||||\" lead\"||env:prod;team:a,b;owner:x;y||EUR\r\n"
            + "0.00000000||-2.50000000||\"trail \"||\ttab||=SUM(A1)||\"line1\r\n"
            + "line2\"||rg||Marketplace||||Premium||caf\u00E9 \u20AC||||USD\r\n",
        ["CostByResource__nl-NL-current"] =
            "Cost;CostUSD;ResourceId;ResourceType;ResourceLocation;ChargeType;ResourceGroupName;PublisherType;ServiceName;ServiceTier;Meter;Tags;Currency\r\n"
            + "1234,56789123;0,10000000;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;West Europe;Usage;\"a;b\";Azure;\"say \"\"hi\"\"\";;\" lead\";\"env:prod;team:a,b;owner:x;y\";EUR\r\n"
            + "0,00000000;-2,50000000;\"trail \";\ttab;=SUM(A1);\"line1\r\n"
            + "line2\";rg;Marketplace;;Premium;caf\u00E9 \u20AC;;USD\r\n",
        ["CostByResource__nl-NL-override"] =
            "Cost;CostUSD;ResourceId;ResourceType;ResourceLocation;ChargeType;ResourceGroupName;PublisherType;ServiceName;ServiceTier;Meter;Tags;Currency\r\n"
            + "1234,56789123;0,10000000;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;West Europe;Usage;\"a;b\";Azure;\"say \"\"hi\"\"\";;\" lead\";\"env:prod;team:a,b;owner:x;y\";EUR\r\n"
            + "0,00000000;-2,50000000;\"trail \";\ttab;=SUM(A1);\"line1\r\n"
            + "line2\";rg;Marketplace;;Premium;caf\u00E9 \u20AC;;USD\r\n",
        ["CostByResource__non-ascii-separator"] =
            "Cost\u061BCostUSD\u061BResourceId\u061BResourceType\u061BResourceLocation\u061BChargeType\u061BResourceGroupName\u061BPublisherType\u061BServiceName\u061BServiceTier\u061BMeter\u061BTags\u061BCurrency\r\n"
            + "1234.56789123\u061B0.10000000\u061B/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\u061BMicrosoft.Compute/virtualMachines\u061BWest Europe\u061BUsage\u061Ba;b\u061BAzure\u061B\"say \"\"hi\"\"\"\u061B\u061B\" lead\"\u061Benv:prod;team:a,b;owner:x;y\u061BEUR\r\n"
            + "0.00000000\u061B-2.50000000\u061B\"trail \"\u061B\ttab\u061B=SUM(A1)\u061B\"line1\r\n"
            + "line2\"\u061Brg\u061BMarketplace\u061B\u061BPremium\u061Bcaf\u00E9 \u20AC\u061B\u061BUSD\r\n",
        ["CostByTag__en-US"] =
            "Tag,Value,ResourceId,ResourceType,ResourceGroup,ResourceLocation,Cost,Currency,CostUsd\r\n"
            + "env,prod,\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,a;b,West Europe,1234.56789123,EUR,0.10000000\r\n"
            + "env,prod,\"trail \",\ttab,rg,=SUM(A1),0.00000000,USD,-2.50000000\r\n"
            + "env,\"a,b\",\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,a;b,West Europe,1234.56789123,EUR,0.10000000\r\n"
            + "\"say \"\"hi\"\"\",a;b,\"trail \",\ttab,rg,=SUM(A1),0.00000000,USD,-2.50000000\r\n",
        ["CostByTag__invariant-override"] =
            "Tag,Value,ResourceId,ResourceType,ResourceGroup,ResourceLocation,Cost,Currency,CostUsd\r\n"
            + "env,prod,\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,a;b,West Europe,1234.56789123,EUR,0.10000000\r\n"
            + "env,prod,\"trail \",\ttab,rg,=SUM(A1),0.00000000,USD,-2.50000000\r\n"
            + "env,\"a,b\",\"/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\",Microsoft.Compute/virtualMachines,a;b,West Europe,1234.56789123,EUR,0.10000000\r\n"
            + "\"say \"\"hi\"\"\",a;b,\"trail \",\ttab,rg,=SUM(A1),0.00000000,USD,-2.50000000\r\n",
        ["CostByTag__multi-char-separator"] =
            "Tag||Value||ResourceId||ResourceType||ResourceGroup||ResourceLocation||Cost||Currency||CostUsd\r\n"
            + "env||prod||/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1||Microsoft.Compute/virtualMachines||a;b||West Europe||1234.56789123||EUR||0.10000000\r\n"
            + "env||prod||\"trail \"||\ttab||rg||=SUM(A1)||0.00000000||USD||-2.50000000\r\n"
            + "env||a,b||/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1||Microsoft.Compute/virtualMachines||a;b||West Europe||1234.56789123||EUR||0.10000000\r\n"
            + "\"say \"\"hi\"\"\"||a;b||\"trail \"||\ttab||rg||=SUM(A1)||0.00000000||USD||-2.50000000\r\n",
        ["CostByTag__nl-NL-current"] =
            "Tag;Value;ResourceId;ResourceType;ResourceGroup;ResourceLocation;Cost;Currency;CostUsd\r\n"
            + "env;prod;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;\"a;b\";West Europe;1234,56789123;EUR;0,10000000\r\n"
            + "env;prod;\"trail \";\ttab;rg;=SUM(A1);0,00000000;USD;-2,50000000\r\n"
            + "env;a,b;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;\"a;b\";West Europe;1234,56789123;EUR;0,10000000\r\n"
            + "\"say \"\"hi\"\"\";\"a;b\";\"trail \";\ttab;rg;=SUM(A1);0,00000000;USD;-2,50000000\r\n",
        ["CostByTag__nl-NL-override"] =
            "Tag;Value;ResourceId;ResourceType;ResourceGroup;ResourceLocation;Cost;Currency;CostUsd\r\n"
            + "env;prod;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;\"a;b\";West Europe;1234,56789123;EUR;0,10000000\r\n"
            + "env;prod;\"trail \";\ttab;rg;=SUM(A1);0,00000000;USD;-2,50000000\r\n"
            + "env;a,b;/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1;Microsoft.Compute/virtualMachines;\"a;b\";West Europe;1234,56789123;EUR;0,10000000\r\n"
            + "\"say \"\"hi\"\"\";\"a;b\";\"trail \";\ttab;rg;=SUM(A1);0,00000000;USD;-2,50000000\r\n",
        ["CostByTag__non-ascii-separator"] =
            "Tag\u061BValue\u061BResourceId\u061BResourceType\u061BResourceGroup\u061BResourceLocation\u061BCost\u061BCurrency\u061BCostUsd\r\n"
            + "env\u061Bprod\u061B/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\u061BMicrosoft.Compute/virtualMachines\u061Ba;b\u061BWest Europe\u061B1234.56789123\u061BEUR\u061B0.10000000\r\n"
            + "env\u061Bprod\u061B\"trail \"\u061B\ttab\u061Brg\u061B=SUM(A1)\u061B0.00000000\u061BUSD\u061B-2.50000000\r\n"
            + "env\u061Ba,b\u061B/subscriptions/1/resourceGroups/rg/providers/Microsoft.Compute/virtualMachines/vm,1\u061BMicrosoft.Compute/virtualMachines\u061Ba;b\u061BWest Europe\u061B1234.56789123\u061BEUR\u061B0.10000000\r\n"
            + "\"say \"\"hi\"\"\"\u061Ba;b\u061B\"trail \"\u061B\ttab\u061Brg\u061B=SUM(A1)\u061B0.00000000\u061BUSD\u061B-2.50000000\r\n",
        ["DailyCost-Tags-Empty__en-US"] =
            "",
        ["DailyCost-Tags-Empty__invariant-override"] =
            "",
        ["DailyCost-Tags-Empty__multi-char-separator"] =
            "",
        ["DailyCost-Tags-Empty__nl-NL-current"] =
            "",
        ["DailyCost-Tags-Empty__nl-NL-override"] =
            "",
        ["DailyCost-Tags-Empty__non-ascii-separator"] =
            "",
        ["DailyCost-Tags-SkipHeader__en-US"] =
            "\"a,b\",{d:2024-03-01},12.50000000,EUR,13.75000000,,\"say \"\"hi\"\"\",\"One, Two\"\r\n"
            + "\" lead\",{d:2024-03-02},1234567.89100000,USD,0.00000000,,,\r\n"
            + "\"line1\n"
            + "line2\",{d:2024-12-31},-1.00000000,USD,-1.10000000,42,,a;b\r\n",
        ["DailyCost-Tags-SkipHeader__invariant-override"] =
            "\"a,b\",{d:2024-03-01},12.50000000,EUR,13.75000000,,\"say \"\"hi\"\"\",\"One, Two\"\r\n"
            + "\" lead\",{d:2024-03-02},1234567.89100000,USD,0.00000000,,,\r\n"
            + "\"line1\n"
            + "line2\",{d:2024-12-31},-1.00000000,USD,-1.10000000,42,,a;b\r\n",
        ["DailyCost-Tags-SkipHeader__multi-char-separator"] =
            "a,b||{d:2024-03-01}||12.50000000||EUR||13.75000000||||\"say \"\"hi\"\"\"||One, Two\r\n"
            + "\" lead\"||{d:2024-03-02}||1234567.89100000||USD||0.00000000||||||\r\n"
            + "\"line1\n"
            + "line2\"||{d:2024-12-31}||-1.00000000||USD||-1.10000000||42||||a;b\r\n",
        ["DailyCost-Tags-SkipHeader__nl-NL-current"] =
            "a,b;{d:2024-03-01};12,50000000;EUR;13,75000000;;\"say \"\"hi\"\"\";One, Two\r\n"
            + "\" lead\";{d:2024-03-02};1234567,89100000;USD;0,00000000;;;\r\n"
            + "\"line1\n"
            + "line2\";{d:2024-12-31};-1,00000000;USD;-1,10000000;42;;\"a;b\"\r\n",
        ["DailyCost-Tags-SkipHeader__nl-NL-override"] =
            "a,b;{d:2024-03-01};12,50000000;EUR;13,75000000;;\"say \"\"hi\"\"\";One, Two\r\n"
            + "\" lead\";{d:2024-03-02};1234567,89100000;USD;0,00000000;;;\r\n"
            + "\"line1\n"
            + "line2\";{d:2024-12-31};-1,00000000;USD;-1,10000000;42;;\"a;b\"\r\n",
        ["DailyCost-Tags-SkipHeader__non-ascii-separator"] =
            "a,b\u061B{d:2024-03-01}\u061B12.50000000\u061BEUR\u061B13.75000000\u061B\u061B\"say \"\"hi\"\"\"\u061BOne, Two\r\n"
            + "\" lead\"\u061B{d:2024-03-02}\u061B1234567.89100000\u061BUSD\u061B0.00000000\u061B\u061B\u061B\r\n"
            + "\"line1\n"
            + "line2\"\u061B{d:2024-12-31}\u061B-1.00000000\u061BUSD\u061B-1.10000000\u061B42\u061B\u061Ba;b\r\n",
        ["DailyCost-Tags__en-US"] =
            "Name,Date,Cost,Currency,CostUsd,Cost Center,Env,Team\r\n"
            + "\"a,b\",{d:2024-03-01},12.50000000,EUR,13.75000000,,\"say \"\"hi\"\"\",\"One, Two\"\r\n"
            + "\" lead\",{d:2024-03-02},1234567.89100000,USD,0.00000000,,,\r\n"
            + "\"line1\n"
            + "line2\",{d:2024-12-31},-1.00000000,USD,-1.10000000,42,,a;b\r\n",
        ["DailyCost-Tags__invariant-override"] =
            "Name,Date,Cost,Currency,CostUsd,Cost Center,Env,Team\r\n"
            + "\"a,b\",{d:2024-03-01},12.50000000,EUR,13.75000000,,\"say \"\"hi\"\"\",\"One, Two\"\r\n"
            + "\" lead\",{d:2024-03-02},1234567.89100000,USD,0.00000000,,,\r\n"
            + "\"line1\n"
            + "line2\",{d:2024-12-31},-1.00000000,USD,-1.10000000,42,,a;b\r\n",
        ["DailyCost-Tags__multi-char-separator"] =
            "Name||Date||Cost||Currency||CostUsd||Cost Center||Env||Team\r\n"
            + "a,b||{d:2024-03-01}||12.50000000||EUR||13.75000000||||\"say \"\"hi\"\"\"||One, Two\r\n"
            + "\" lead\"||{d:2024-03-02}||1234567.89100000||USD||0.00000000||||||\r\n"
            + "\"line1\n"
            + "line2\"||{d:2024-12-31}||-1.00000000||USD||-1.10000000||42||||a;b\r\n",
        ["DailyCost-Tags__nl-NL-current"] =
            "Name;Date;Cost;Currency;CostUsd;Cost Center;Env;Team\r\n"
            + "a,b;{d:2024-03-01};12,50000000;EUR;13,75000000;;\"say \"\"hi\"\"\";One, Two\r\n"
            + "\" lead\";{d:2024-03-02};1234567,89100000;USD;0,00000000;;;\r\n"
            + "\"line1\n"
            + "line2\";{d:2024-12-31};-1,00000000;USD;-1,10000000;42;;\"a;b\"\r\n",
        ["DailyCost-Tags__nl-NL-override"] =
            "Name;Date;Cost;Currency;CostUsd;Cost Center;Env;Team\r\n"
            + "a,b;{d:2024-03-01};12,50000000;EUR;13,75000000;;\"say \"\"hi\"\"\";One, Two\r\n"
            + "\" lead\";{d:2024-03-02};1234567,89100000;USD;0,00000000;;;\r\n"
            + "\"line1\n"
            + "line2\";{d:2024-12-31};-1,00000000;USD;-1,10000000;42;;\"a;b\"\r\n",
        ["DailyCost-Tags__non-ascii-separator"] =
            "Name\u061BDate\u061BCost\u061BCurrency\u061BCostUsd\u061BCost Center\u061BEnv\u061BTeam\r\n"
            + "a,b\u061B{d:2024-03-01}\u061B12.50000000\u061BEUR\u061B13.75000000\u061B\u061B\"say \"\"hi\"\"\"\u061BOne, Two\r\n"
            + "\" lead\"\u061B{d:2024-03-02}\u061B1234567.89100000\u061BUSD\u061B0.00000000\u061B\u061B\u061B\r\n"
            + "\"line1\n"
            + "line2\"\u061B{d:2024-12-31}\u061B-1.00000000\u061BUSD\u061B-1.10000000\u061B42\u061B\u061Ba;b\r\n",
        ["DailyCost__en-US"] =
            "Date,Name,Cost,CostUsd,Currency,Tags\r\n"
            + "{d:2024-03-01},\"a,b\",12.50000000,13.75000000,EUR,\"Team:One, Two;Env:say \"\"hi\"\"\"\r\n"
            + "{d:2024-03-02},\" lead\",1234567.89100000,0.00000000,USD,\r\n"
            + "{d:2024-12-31},\"line1\n"
            + "line2\",-1.00000000,-1.10000000,USD,Team:a;b;Cost Center:42\r\n",
        ["DailyCost__invariant-override"] =
            "Date,Name,Cost,CostUsd,Currency,Tags\r\n"
            + "{d:2024-03-01},\"a,b\",12.50000000,13.75000000,EUR,\"Team:One, Two;Env:say \"\"hi\"\"\"\r\n"
            + "{d:2024-03-02},\" lead\",1234567.89100000,0.00000000,USD,\r\n"
            + "{d:2024-12-31},\"line1\n"
            + "line2\",-1.00000000,-1.10000000,USD,Team:a;b;Cost Center:42\r\n",
        ["DailyCost__multi-char-separator"] =
            "Date||Name||Cost||CostUsd||Currency||Tags\r\n"
            + "{d:2024-03-01}||a,b||12.50000000||13.75000000||EUR||\"Team:One, Two;Env:say \"\"hi\"\"\"\r\n"
            + "{d:2024-03-02}||\" lead\"||1234567.89100000||0.00000000||USD||\r\n"
            + "{d:2024-12-31}||\"line1\n"
            + "line2\"||-1.00000000||-1.10000000||USD||Team:a;b;Cost Center:42\r\n",
        ["DailyCost__nl-NL-current"] =
            "Date;Name;Cost;CostUsd;Currency;Tags\r\n"
            + "{d:2024-03-01};a,b;12,50000000;13,75000000;EUR;\"Team:One, Two;Env:say \"\"hi\"\"\"\r\n"
            + "{d:2024-03-02};\" lead\";1234567,89100000;0,00000000;USD;\r\n"
            + "{d:2024-12-31};\"line1\n"
            + "line2\";-1,00000000;-1,10000000;USD;\"Team:a;b;Cost Center:42\"\r\n",
        ["DailyCost__nl-NL-override"] =
            "Date;Name;Cost;CostUsd;Currency;Tags\r\n"
            + "{d:2024-03-01};a,b;12,50000000;13,75000000;EUR;\"Team:One, Two;Env:say \"\"hi\"\"\"\r\n"
            + "{d:2024-03-02};\" lead\";1234567,89100000;0,00000000;USD;\r\n"
            + "{d:2024-12-31};\"line1\n"
            + "line2\";-1,00000000;-1,10000000;USD;\"Team:a;b;Cost Center:42\"\r\n",
        ["DailyCost__non-ascii-separator"] =
            "Date\u061BName\u061BCost\u061BCostUsd\u061BCurrency\u061BTags\r\n"
            + "{d:2024-03-01}\u061Ba,b\u061B12.50000000\u061B13.75000000\u061BEUR\u061B\"Team:One, Two;Env:say \"\"hi\"\"\"\r\n"
            + "{d:2024-03-02}\u061B\" lead\"\u061B1234567.89100000\u061B0.00000000\u061BUSD\u061B\r\n"
            + "{d:2024-12-31}\u061B\"line1\n"
            + "line2\"\u061B-1.00000000\u061B-1.10000000\u061BUSD\u061BTeam:a;b;Cost Center:42\r\n",
        ["DevTest__en-US"] =
            "ResourceName,ResourceGroup,Product,MeterName,Region,Currency,UnitOfMeasure,Quantity,CurrentUnitPrice,CurrentCost,DevTestUnitPrice,DevTestCost,Savings,SavingsPercentage\r\n"
            + "\"a,b\",rg,Product,\"say \"\"hi\"\"\",westeurope,EUR,1 Hour,744.00000000,0.12345679,91.85185100,0.10000000,74.40000000,17.45185100,19.00000010\r\n"
            + "vm2,a;b,Product,meter,eastus,USD,1 Hour,1.50000000,2.00000000,3.00000000,,,,\r\n",
        ["DevTest__invariant-override"] =
            "ResourceName,ResourceGroup,Product,MeterName,Region,Currency,UnitOfMeasure,Quantity,CurrentUnitPrice,CurrentCost,DevTestUnitPrice,DevTestCost,Savings,SavingsPercentage\r\n"
            + "\"a,b\",rg,Product,\"say \"\"hi\"\"\",westeurope,EUR,1 Hour,744.00000000,0.12345679,91.85185100,0.10000000,74.40000000,17.45185100,19.00000010\r\n"
            + "vm2,a;b,Product,meter,eastus,USD,1 Hour,1.50000000,2.00000000,3.00000000,,,,\r\n",
        ["DevTest__multi-char-separator"] =
            "ResourceName||ResourceGroup||Product||MeterName||Region||Currency||UnitOfMeasure||Quantity||CurrentUnitPrice||CurrentCost||DevTestUnitPrice||DevTestCost||Savings||SavingsPercentage\r\n"
            + "a,b||rg||Product||\"say \"\"hi\"\"\"||westeurope||EUR||1 Hour||744.00000000||0.12345679||91.85185100||0.10000000||74.40000000||17.45185100||19.00000010\r\n"
            + "vm2||a;b||Product||meter||eastus||USD||1 Hour||1.50000000||2.00000000||3.00000000||||||||\r\n",
        ["DevTest__nl-NL-current"] =
            "ResourceName;ResourceGroup;Product;MeterName;Region;Currency;UnitOfMeasure;Quantity;CurrentUnitPrice;CurrentCost;DevTestUnitPrice;DevTestCost;Savings;SavingsPercentage\r\n"
            + "a,b;rg;Product;\"say \"\"hi\"\"\";westeurope;EUR;1 Hour;744,00000000;0,12345679;91,85185100;0,10000000;74,40000000;17,45185100;19,00000010\r\n"
            + "vm2;\"a;b\";Product;meter;eastus;USD;1 Hour;1,50000000;2,00000000;3,00000000;;;;\r\n",
        ["DevTest__nl-NL-override"] =
            "ResourceName;ResourceGroup;Product;MeterName;Region;Currency;UnitOfMeasure;Quantity;CurrentUnitPrice;CurrentCost;DevTestUnitPrice;DevTestCost;Savings;SavingsPercentage\r\n"
            + "a,b;rg;Product;\"say \"\"hi\"\"\";westeurope;EUR;1 Hour;744,00000000;0,12345679;91,85185100;0,10000000;74,40000000;17,45185100;19,00000010\r\n"
            + "vm2;\"a;b\";Product;meter;eastus;USD;1 Hour;1,50000000;2,00000000;3,00000000;;;;\r\n",
        ["DevTest__non-ascii-separator"] =
            "ResourceName\u061BResourceGroup\u061BProduct\u061BMeterName\u061BRegion\u061BCurrency\u061BUnitOfMeasure\u061BQuantity\u061BCurrentUnitPrice\u061BCurrentCost\u061BDevTestUnitPrice\u061BDevTestCost\u061BSavings\u061BSavingsPercentage\r\n"
            + "a,b\u061Brg\u061BProduct\u061B\"say \"\"hi\"\"\"\u061Bwesteurope\u061BEUR\u061B1 Hour\u061B744.00000000\u061B0.12345679\u061B91.85185100\u061B0.10000000\u061B74.40000000\u061B17.45185100\u061B19.00000010\r\n"
            + "vm2\u061Ba;b\u061BProduct\u061Bmeter\u061Beastus\u061BUSD\u061B1 Hour\u061B1.50000000\u061B2.00000000\u061B3.00000000\u061B\u061B\u061B\u061B\r\n",
        ["Diff__en-US"] =
            "Category,Name,SourceCost,TargetCost,Change,Currency\r\n"
            + "ServiceName,Virtual Machines,10.00000000,15.00000000,5.00000000,\"a,b\"\r\n"
            + "ServiceName,a;b,1.25000000,1.87500000,0.62500000,EUR\r\n"
            + "Location,\" lead\",3.33333333,5.00000000,1.66666667,USD\r\n"
            + "ResourceGroup,rg-prod,8.00000000,12.00000000,4.00000000,USD\r\n"
            + "ResourceGroup,\"line1\n"
            + "line2\",2.00000000,2.00000000,0.00000000,USD\r\n",
        ["Diff__invariant-override"] =
            "Category,Name,SourceCost,TargetCost,Change,Currency\r\n"
            + "ServiceName,Virtual Machines,10.00000000,15.00000000,5.00000000,\"a,b\"\r\n"
            + "ServiceName,a;b,1.25000000,1.87500000,0.62500000,EUR\r\n"
            + "Location,\" lead\",3.33333333,5.00000000,1.66666667,USD\r\n"
            + "ResourceGroup,rg-prod,8.00000000,12.00000000,4.00000000,USD\r\n"
            + "ResourceGroup,\"line1\n"
            + "line2\",2.00000000,2.00000000,0.00000000,USD\r\n",
        ["Diff__multi-char-separator"] =
            "Category||Name||SourceCost||TargetCost||Change||Currency\r\n"
            + "ServiceName||Virtual Machines||10.00000000||15.00000000||5.00000000||a,b\r\n"
            + "ServiceName||a;b||1.25000000||1.87500000||0.62500000||EUR\r\n"
            + "Location||\" lead\"||3.33333333||5.00000000||1.66666667||USD\r\n"
            + "ResourceGroup||rg-prod||8.00000000||12.00000000||4.00000000||USD\r\n"
            + "ResourceGroup||\"line1\n"
            + "line2\"||2.00000000||2.00000000||0.00000000||USD\r\n",
        ["Diff__nl-NL-current"] =
            "Category;Name;SourceCost;TargetCost;Change;Currency\r\n"
            + "ServiceName;Virtual Machines;10,00000000;15,00000000;5,00000000;a,b\r\n"
            + "ServiceName;\"a;b\";1,25000000;1,87500000;0,62500000;EUR\r\n"
            + "Location;\" lead\";3,33333333;5,00000000;1,66666667;USD\r\n"
            + "ResourceGroup;rg-prod;8,00000000;12,00000000;4,00000000;USD\r\n"
            + "ResourceGroup;\"line1\n"
            + "line2\";2,00000000;2,00000000;0,00000000;USD\r\n",
        ["Diff__nl-NL-override"] =
            "Category;Name;SourceCost;TargetCost;Change;Currency\r\n"
            + "ServiceName;Virtual Machines;10,00000000;15,00000000;5,00000000;a,b\r\n"
            + "ServiceName;\"a;b\";1,25000000;1,87500000;0,62500000;EUR\r\n"
            + "Location;\" lead\";3,33333333;5,00000000;1,66666667;USD\r\n"
            + "ResourceGroup;rg-prod;8,00000000;12,00000000;4,00000000;USD\r\n"
            + "ResourceGroup;\"line1\n"
            + "line2\";2,00000000;2,00000000;0,00000000;USD\r\n",
        ["Diff__non-ascii-separator"] =
            "Category\u061BName\u061BSourceCost\u061BTargetCost\u061BChange\u061BCurrency\r\n"
            + "ServiceName\u061BVirtual Machines\u061B10.00000000\u061B15.00000000\u061B5.00000000\u061Ba,b\r\n"
            + "ServiceName\u061Ba;b\u061B1.25000000\u061B1.87500000\u061B0.62500000\u061BEUR\r\n"
            + "Location\u061B\" lead\"\u061B3.33333333\u061B5.00000000\u061B1.66666667\u061BUSD\r\n"
            + "ResourceGroup\u061Brg-prod\u061B8.00000000\u061B12.00000000\u061B4.00000000\u061BUSD\r\n"
            + "ResourceGroup\u061B\"line1\n"
            + "line2\"\u061B2.00000000\u061B2.00000000\u061B0.00000000\u061BUSD\r\n",
        ["PricesPerRegion__en-US"] =
            "kind,id,name,type,tags,properties,East US,West Europe\r\n"
            + "legacy,/usage/1,\"a,b\",Microsoft.Consumption/usageDetails,env:prod;cc:1;2,AzureCostCli.CostApi.UsageProperties,1234.50000000,0.12345679\r\n"
            + "modern,/usage/2,\"say \"\"hi\"\"\",t,,,0.00000000,\r\n",
        ["PricesPerRegion__invariant-override"] =
            "kind,id,name,type,tags,properties,East US,West Europe\r\n"
            + "legacy,/usage/1,\"a,b\",Microsoft.Consumption/usageDetails,env:prod;cc:1;2,AzureCostCli.CostApi.UsageProperties,1234.50000000,0.12345679\r\n"
            + "modern,/usage/2,\"say \"\"hi\"\"\",t,,,0.00000000,\r\n",
        ["PricesPerRegion__multi-char-separator"] =
            "kind||id||name||type||tags||properties||East US||West Europe\r\n"
            + "legacy||/usage/1||a,b||Microsoft.Consumption/usageDetails||env:prod;cc:1;2||AzureCostCli.CostApi.UsageProperties||1234.50000000||0.12345679\r\n"
            + "modern||/usage/2||\"say \"\"hi\"\"\"||t||||||0.00000000||\r\n",
        ["PricesPerRegion__nl-NL-current"] =
            "kind;id;name;type;tags;properties;East US;West Europe\r\n"
            + "legacy;/usage/1;a,b;Microsoft.Consumption/usageDetails;\"env:prod;cc:1;2\";AzureCostCli.CostApi.UsageProperties;1234,50000000;0,12345679\r\n"
            + "modern;/usage/2;\"say \"\"hi\"\"\";t;;;0,00000000;\r\n",
        ["PricesPerRegion__nl-NL-override"] =
            "kind;id;name;type;tags;properties;East US;West Europe\r\n"
            + "legacy;/usage/1;a,b;Microsoft.Consumption/usageDetails;\"env:prod;cc:1;2\";AzureCostCli.CostApi.UsageProperties;1234,50000000;0,12345679\r\n"
            + "modern;/usage/2;\"say \"\"hi\"\"\";t;;;0,00000000;\r\n",
        ["PricesPerRegion__non-ascii-separator"] =
            "kind\u061Bid\u061Bname\u061Btype\u061Btags\u061Bproperties\u061BEast US\u061BWest Europe\r\n"
            + "legacy\u061B/usage/1\u061Ba,b\u061BMicrosoft.Consumption/usageDetails\u061Benv:prod;cc:1;2\u061BAzureCostCli.CostApi.UsageProperties\u061B1234.50000000\u061B0.12345679\r\n"
            + "modern\u061B/usage/2\u061B\"say \"\"hi\"\"\"\u061Bt\u061B\u061B\u061B0.00000000\u061B\r\n",
        ["Regions-SkipHeader__en-US"] =
            "westeurope,Europe,europe,West Europe,Netherlands,52.36670000,4.90000000,region,True,2014,iso,soc,False,\"a,b\",public,az,northeurope,\"https://x/?a=1,2\",,northeurope,\r\n"
            + "x,\"say \"\"hi\"\"\",g,\" lead\",a;b,-33.86000000,151.20000000,t,False,,True,d,a,z,p,q,s1,s2,s3,i\r\n",
        ["Regions-SkipHeader__invariant-override"] =
            "westeurope,Europe,europe,West Europe,Netherlands,52.36670000,4.90000000,region,True,2014,iso,soc,False,\"a,b\",public,az,northeurope,\"https://x/?a=1,2\",,northeurope,\r\n"
            + "x,\"say \"\"hi\"\"\",g,\" lead\",a;b,-33.86000000,151.20000000,t,False,,True,d,a,z,p,q,s1,s2,s3,i\r\n",
        ["Regions-SkipHeader__multi-char-separator"] =
            "westeurope||Europe||europe||West Europe||Netherlands||52.36670000||4.90000000||region||True||2014||iso||soc||False||a,b||public||az||northeurope||https://x/?a=1,2||||northeurope||\r\n"
            + "x||\"say \"\"hi\"\"\"||g||\" lead\"||a;b||-33.86000000||151.20000000||t||False||||True||d||a||z||p||q||s1||s2||s3||i\r\n",
        ["Regions-SkipHeader__nl-NL-current"] =
            "westeurope;Europe;europe;West Europe;Netherlands;52,36670000;4,90000000;region;True;2014;iso;soc;False;a,b;public;az;northeurope;https://x/?a=1,2;;northeurope;\r\n"
            + "x;\"say \"\"hi\"\"\";g;\" lead\";\"a;b\";-33,86000000;151,20000000;t;False;;True;d;a;z;p;q;s1;s2;s3;i\r\n",
        ["Regions-SkipHeader__nl-NL-override"] =
            "westeurope;Europe;europe;West Europe;Netherlands;52,36670000;4,90000000;region;True;2014;iso;soc;False;a,b;public;az;northeurope;https://x/?a=1,2;;northeurope;\r\n"
            + "x;\"say \"\"hi\"\"\";g;\" lead\";\"a;b\";-33,86000000;151,20000000;t;False;;True;d;a;z;p;q;s1;s2;s3;i\r\n",
        ["Regions-SkipHeader__non-ascii-separator"] =
            "westeurope\u061BEurope\u061Beurope\u061BWest Europe\u061BNetherlands\u061B52.36670000\u061B4.90000000\u061Bregion\u061BTrue\u061B2014\u061Biso\u061Bsoc\u061BFalse\u061Ba,b\u061Bpublic\u061Baz\u061Bnortheurope\u061Bhttps://x/?a=1,2\u061B\u061Bnortheurope\u061B\r\n"
            + "x\u061B\"say \"\"hi\"\"\"\u061Bg\u061B\" lead\"\u061Ba;b\u061B-33.86000000\u061B151.20000000\u061Bt\u061BFalse\u061B\u061BTrue\u061Bd\u061Ba\u061Bz\u061Bp\u061Bq\u061Bs1\u061Bs2\u061Bs3\u061Bi\r\n",
        ["Regions__en-US"] =
            "id,continent,geographyId,displayName,location,latitude,longitude,typeId,isOpen,yearOpen,hasGroundStation,dataResidency,availableTo,availabilityZonesId,productsByRegionLink,productsByRegionLinkNonRegional\r\n"
            + "westeurope,Europe,europe,West Europe,Netherlands,52.36670000,4.90000000,region,True,2014,False,\"a,b\",public,az,\"https://x/?a=1,2\",\r\n"
            + "x,\"say \"\"hi\"\"\",g,\" lead\",a;b,-33.86000000,151.20000000,t,False,,True,d,a,z,p,q\r\n",
        ["Regions__invariant-override"] =
            "id,continent,geographyId,displayName,location,latitude,longitude,typeId,isOpen,yearOpen,hasGroundStation,dataResidency,availableTo,availabilityZonesId,productsByRegionLink,productsByRegionLinkNonRegional\r\n"
            + "westeurope,Europe,europe,West Europe,Netherlands,52.36670000,4.90000000,region,True,2014,False,\"a,b\",public,az,\"https://x/?a=1,2\",\r\n"
            + "x,\"say \"\"hi\"\"\",g,\" lead\",a;b,-33.86000000,151.20000000,t,False,,True,d,a,z,p,q\r\n",
        ["Regions__multi-char-separator"] =
            "id||continent||geographyId||displayName||location||latitude||longitude||typeId||isOpen||yearOpen||hasGroundStation||dataResidency||availableTo||availabilityZonesId||productsByRegionLink||productsByRegionLinkNonRegional\r\n"
            + "westeurope||Europe||europe||West Europe||Netherlands||52.36670000||4.90000000||region||True||2014||False||a,b||public||az||https://x/?a=1,2||\r\n"
            + "x||\"say \"\"hi\"\"\"||g||\" lead\"||a;b||-33.86000000||151.20000000||t||False||||True||d||a||z||p||q\r\n",
        ["Regions__nl-NL-current"] =
            "id;continent;geographyId;displayName;location;latitude;longitude;typeId;isOpen;yearOpen;hasGroundStation;dataResidency;availableTo;availabilityZonesId;productsByRegionLink;productsByRegionLinkNonRegional\r\n"
            + "westeurope;Europe;europe;West Europe;Netherlands;52,36670000;4,90000000;region;True;2014;False;a,b;public;az;https://x/?a=1,2;\r\n"
            + "x;\"say \"\"hi\"\"\";g;\" lead\";\"a;b\";-33,86000000;151,20000000;t;False;;True;d;a;z;p;q\r\n",
        ["Regions__nl-NL-override"] =
            "id;continent;geographyId;displayName;location;latitude;longitude;typeId;isOpen;yearOpen;hasGroundStation;dataResidency;availableTo;availabilityZonesId;productsByRegionLink;productsByRegionLinkNonRegional\r\n"
            + "westeurope;Europe;europe;West Europe;Netherlands;52,36670000;4,90000000;region;True;2014;False;a,b;public;az;https://x/?a=1,2;\r\n"
            + "x;\"say \"\"hi\"\"\";g;\" lead\";\"a;b\";-33,86000000;151,20000000;t;False;;True;d;a;z;p;q\r\n",
        ["Regions__non-ascii-separator"] =
            "id\u061Bcontinent\u061BgeographyId\u061BdisplayName\u061Blocation\u061Blatitude\u061Blongitude\u061BtypeId\u061BisOpen\u061ByearOpen\u061BhasGroundStation\u061BdataResidency\u061BavailableTo\u061BavailabilityZonesId\u061BproductsByRegionLink\u061BproductsByRegionLinkNonRegional\r\n"
            + "westeurope\u061BEurope\u061Beurope\u061BWest Europe\u061BNetherlands\u061B52.36670000\u061B4.90000000\u061Bregion\u061BTrue\u061B2014\u061BFalse\u061Ba,b\u061Bpublic\u061Baz\u061Bhttps://x/?a=1,2\u061B\r\n"
            + "x\u061B\"say \"\"hi\"\"\"\u061Bg\u061B\" lead\"\u061Ba;b\u061B-33.86000000\u061B151.20000000\u061Bt\u061BFalse\u061B\u061BTrue\u061Bd\u061Ba\u061Bz\u061Bp\u061Bq\r\n",
        ["Threshold-Exceeded__en-US"] =
            "SubCommand,IsThresholdExceeded,ActualValue,ThresholdValue,Message\r\n"
            + "daily-change,True,1234.5679,-0.5000,\"say \"\"hi\"\" a;ba,b\"\r\n",
        ["Threshold-Exceeded__invariant-override"] =
            "SubCommand,IsThresholdExceeded,ActualValue,ThresholdValue,Message\r\n"
            + "daily-change,True,1234.5679,-0.5000,\"say \"\"hi\"\" a;ba,b\"\r\n",
        ["Threshold-Exceeded__multi-char-separator"] =
            "SubCommand||IsThresholdExceeded||ActualValue||ThresholdValue||Message\r\n"
            + "daily-change||True||1234.5679||-0.5000||\"say \"\"hi\"\" a;ba,b\"\r\n",
        ["Threshold-Exceeded__nl-NL-current"] =
            "SubCommand;IsThresholdExceeded;ActualValue;ThresholdValue;Message\r\n"
            + "daily-change;True;1234,5679;-0,5000;\"say \"\"hi\"\" a;ba,b\"\r\n",
        ["Threshold-Exceeded__nl-NL-override"] =
            "SubCommand;IsThresholdExceeded;ActualValue;ThresholdValue;Message\r\n"
            + "daily-change;True;1234,5679;-0,5000;\"say \"\"hi\"\" a;ba,b\"\r\n",
        ["Threshold-Exceeded__non-ascii-separator"] =
            "SubCommand\u061BIsThresholdExceeded\u061BActualValue\u061BThresholdValue\u061BMessage\r\n"
            + "daily-change\u061BTrue\u061B1234.5679\u061B-0.5000\u061B\"say \"\"hi\"\" a;ba,b\"\r\n",
        ["Threshold-NoValues__en-US"] =
            "SubCommand,IsThresholdExceeded,ActualValue,ThresholdValue,Message\r\n"
            + "forecast-deviation,False,,,\"line1\n"
            + "line2\"\r\n",
        ["Threshold-NoValues__invariant-override"] =
            "SubCommand,IsThresholdExceeded,ActualValue,ThresholdValue,Message\r\n"
            + "forecast-deviation,False,,,\"line1\n"
            + "line2\"\r\n",
        ["Threshold-NoValues__multi-char-separator"] =
            "SubCommand||IsThresholdExceeded||ActualValue||ThresholdValue||Message\r\n"
            + "forecast-deviation||False||||||\"line1\n"
            + "line2\"\r\n",
        ["Threshold-NoValues__nl-NL-current"] =
            "SubCommand;IsThresholdExceeded;ActualValue;ThresholdValue;Message\r\n"
            + "forecast-deviation;False;;;\"line1\n"
            + "line2\"\r\n",
        ["Threshold-NoValues__nl-NL-override"] =
            "SubCommand;IsThresholdExceeded;ActualValue;ThresholdValue;Message\r\n"
            + "forecast-deviation;False;;;\"line1\n"
            + "line2\"\r\n",
        ["Threshold-NoValues__non-ascii-separator"] =
            "SubCommand\u061BIsThresholdExceeded\u061BActualValue\u061BThresholdValue\u061BMessage\r\n"
            + "forecast-deviation\u061BFalse\u061B\u061B\u061B\"line1\n"
            + "line2\"\r\n",
    };
}
