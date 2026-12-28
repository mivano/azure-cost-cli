using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>An item in a <see cref="ParetoChart"/>.</summary>
public sealed record ParetoItem(string Label, double Value);

/// <summary>
/// A renderable Pareto chart: the largest items first, with the share of the total they make up together.
/// The items that reach the threshold are highlighted.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class ParetoChart : Renderable
{
    /// <summary>Gets the items. Items without a positive value are not drawn.</summary>
    public List<ParetoItem> Items { get; } = [];

    /// <summary>Gets or sets the total, when it is higher than the sum of the items. The difference is part of the others.</summary>
    public double? Total { get; set; }

    /// <summary>Gets or sets the number of items in the total, when it is higher than the number of items in the chart.</summary>
    public int? TotalCount { get; set; }

    /// <summary>Gets or sets the maximum number of rows, including the combined one. Null or 0 means no maximum.</summary>
    public int? MaxItems { get; set; }

    /// <summary>Gets or sets the share of the total to highlight.</summary>
    public double Threshold { get; set; } = 0.8;

    public string OthersLabel { get; set; } = "Others";
    public Color Color { get; set; } = ChartColors.Blue;
    public Color OtherColor { get; set; } = ChartColors.Gray;

    /// <summary>Gets or sets the formatter for values. It returns plain text, not markup.</summary>
    public Func<double, string> ValueFormatter { get; set; } = value => value.ToString("N2", CultureInfo.CurrentCulture);

    private List<ParetoItem> Sorted => Items.Where(i => i.Value > 0 && double.IsFinite(i.Value)).OrderByDescending(i => i.Value).ToList();

    private double EffectiveTotal => Math.Max(Total ?? 0, Sorted.Sum(i => i.Value));

    /// <summary>Gets the number of items needed to reach the threshold, or null when the items do not reach it.</summary>
    public int? CountToThreshold
    {
        get
        {
            var total = EffectiveTotal;
            var sum = 0.0;
            var count = 0;
            foreach (var item in Sorted)
            {
                sum += item.Value;
                count++;
                if (sum >= Threshold * total - 1e-9 * total)
                    return count;
            }

            return null;
        }
    }

    protected override Measurement Measure(RenderOptions options, int maxWidth) => new(maxWidth, maxWidth);

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var sorted = Sorted;
        if (sorted.Count == 0)
            yield break;

        var total = EffectiveTotal;
        var highlighted = CountToThreshold ?? sorted.Count;
        var hasRest = total - sorted.Sum(i => i.Value) > total * 1e-6;
        var keep = MaxItems is > 0 && sorted.Count + (hasRest ? 1 : 0) > MaxItems ? Math.Max(1, MaxItems.Value - 1) : sorted.Count;
        var rows = sorted.Take(keep).ToList();
        var rest = total - rows.Sum(i => i.Value);
        if (rest > total * 1e-6)
            rows.Add(new ParetoItem($"{OthersLabel} ({Math.Max(TotalCount ?? 0, sorted.Count) - keep})", rest));

        var values = rows.Select(r => ValueFormatter(r.Value)).ToList();
        var valueWidth = values.Max(ChartText.GetWidth);
        var percentages = new List<string>();
        var sum = 0.0;
        foreach (var row in rows)
        {
            sum += row.Value;
            percentages.Add((sum / total).ToString("P1", CultureInfo.CurrentCulture));
        }

        var percentageWidth = percentages.Max(ChartText.GetWidth);
        var labelWidth = Math.Min(rows.Max(r => ChartText.GetWidth(ChartText.Clean(r.Label))), Math.Max(6, maxWidth / 3));
        var barWidth = Math.Max(0, maxWidth - labelWidth - valueWidth - percentageWidth - 6);
        var largest = rows[0].Value;

        for (var i = 0; i < rows.Count; i++)
        {
            var isOthers = i >= keep;
            var isHighlighted = !isOthers && i < highlighted;
            // The others are a sum of many items, so a bar would wrongly suggest one large item.
            var bar = isOthers ? "" : ChartText.Bar(rows[i].Value / largest * barWidth, barWidth, options.Unicode);
            yield return new Segment(ChartText.Fit(rows[i].Label, labelWidth, options.Unicode) + "  ",
                isHighlighted ? ChartColors.Bold : Style.Plain);
            yield return new Segment(bar, new Style(isHighlighted ? Color : OtherColor));
            yield return new Segment(new string(' ', barWidth - bar.Length) + "  ");
            yield return new Segment(ChartText.Fit(values[i], valueWidth, options.Unicode, alignRight: true) + "  ");
            yield return new Segment(ChartText.Fit(percentages[i], percentageWidth, options.Unicode, alignRight: true),
                isHighlighted ? ChartColors.Bold : ChartColors.Dim);
            yield return Segment.LineBreak;
        }
    }
}
