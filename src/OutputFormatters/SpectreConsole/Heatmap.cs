using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>A row in a <see cref="Heatmap"/>, with one value per column.</summary>
public sealed record HeatmapRow(string Label, IReadOnlyList<double> Values);

/// <summary>
/// A renderable heatmap: a row per item and a shade per value. All rows use the same scale, which starts at zero.
/// Columns are averaged when there are more than fit.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class Heatmap : Renderable
{
    private const int MaximumCellWidth = 4;

    public List<string> ColumnLabels { get; } = [];
    public List<HeatmapRow> Rows { get; } = [];

    /// <summary>Gets or sets the number of columns that belong together, such as 7 for days, when columns are averaged.</summary>
    public int GroupSize { get; set; } = 1;

    /// <summary>Gets or sets the text below the chart when columns are averaged.</summary>
    public Func<int, string> AverageCaption { get; set; } = count => $"Each cell is the average of {count} columns.";

    /// <summary>Gets or sets the formatter for values. It returns plain text, not markup.</summary>
    public Func<double, string> ValueFormatter { get; set; } = value => value.ToString("N2", CultureInfo.CurrentCulture);

    protected override Measurement Measure(RenderOptions options, int maxWidth) => new(maxWidth, maxWidth);

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        if (Rows.Count == 0 || ColumnLabels.Count == 0)
            yield break;

        var totals = Rows.Select(r => ValueFormatter(r.Values.Sum())).ToList();
        var totalWidth = totals.Max(ChartText.GetWidth);
        var labelWidth = Math.Min(Rows.Max(r => ChartText.GetWidth(ChartText.Clean(r.Label))), Math.Max(6, maxWidth / 4));
        var available = Math.Max(1, maxWidth - labelWidth - totalWidth - 3);

        var rows = Rows.Select(r => ChartText.Average(r.Values, available, GroupSize)).ToList();
        var groupSize = rows.Max(r => r.GroupSize);
        var labels = ColumnLabels.Where((_, i) => i % groupSize == 0).ToList();
        var cellWidth = Math.Clamp(available / labels.Count, 1, MaximumCellWidth);
        var max = rows.SelectMany(r => r.Values).Max();

        // Only name the columns for which there is room.
        var header = "";
        for (var i = 0; i < labels.Count; i++)
        {
            var position = i * cellWidth;
            var used = ChartText.GetWidth(header);
            if ((position == 0 || position >= used + 2) && position + ChartText.GetWidth(labels[i]) <= labels.Count * cellWidth)
                header += new string(' ', position - used) + labels[i];
        }

        yield return new Segment(new string(' ', labelWidth + 1) + header, ChartColors.Dim);
        yield return Segment.LineBreak;

        for (var i = 0; i < Rows.Count; i++)
        {
            yield return new Segment(ChartText.Fit(Rows[i].Label, labelWidth, options.Unicode) + " ");
            foreach (var value in rows[i].Values)
            {
                yield return value > 0
                    ? ColorScale.GetCell(new string(' ', cellWidth), ColorScale.GetLevel(value, 0, max), options)
                    : new Segment(new string(' ', cellWidth));
            }

            yield return new Segment("  " + ChartText.Fit(totals[i], totalWidth, options.Unicode, alignRight: true));
            yield return Segment.LineBreak;
        }

        if (max > 0)
        {
            yield return Segment.LineBreak;
            foreach (var segment in ColorScale.GetLegend(ValueFormatter(0), ValueFormatter(max), maxWidth, options))
                yield return segment;
        }

        if (groupSize > 1)
        {
            yield return new Segment(ChartText.Truncate(AverageCaption(groupSize), maxWidth, options.Unicode), ChartColors.Dim);
            yield return Segment.LineBreak;
        }
    }
}
