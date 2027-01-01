using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>A change in a <see cref="Waterfall"/>.</summary>
public sealed record WaterfallStep(string Label, double Change);

/// <summary>
/// A renderable waterfall chart: a start value, the changes one by one, and the value they add up to.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class Waterfall : Renderable
{
    private const string Gap = "  ";

    public string StartLabel { get; set; } = "Start";
    public string EndLabel { get; set; } = "End";
    public double StartValue { get; set; }

    /// <summary>Gets the end value. It is calculated, so the bars always add up.</summary>
    public double EndValue => StartValue + Steps.Sum(s => s.Change);

    public List<WaterfallStep> Steps { get; } = [];

    /// <summary>Gets or sets the maximum number of changes, including the combined one. Null or 0 means no maximum.</summary>
    public int? MaxSteps { get; set; }

    public string OthersLabel { get; set; } = "Others";

    /// <summary>Gets or sets the smallest change to show on its own row. Smaller ones are combined.</summary>
    public double MinimumChange { get; set; } = 0.005;

    public Color TotalColor { get; set; } = ChartColors.Blue;
    public Color IncreaseColor { get; set; } = ChartColors.Red;
    public Color DecreaseColor { get; set; } = ChartColors.Aqua;

    /// <summary>Gets or sets the formatter for values. It returns plain text, not markup.</summary>
    public Func<double, string> ValueFormatter { get; set; } = value => value.ToString("N2", CultureInfo.CurrentCulture);

    protected override Measurement Measure(RenderOptions options, int maxWidth) => new(maxWidth, maxWidth);

    /// <summary>Returns the largest changes, from the largest increase to the largest decrease, and the rest combined.</summary>
    internal List<WaterfallStep> GetVisibleSteps()
    {
        var sorted = Steps.OrderByDescending(s => Math.Abs(s.Change)).ToList();
        var keep = sorted.Count(s => Math.Abs(s.Change) >= MinimumChange);
        if (MaxSteps is > 0 && keep > MaxSteps)
            keep = MaxSteps.Value - 1;

        var visible = sorted.Take(keep).OrderByDescending(s => s.Change).ToList();
        var rest = sorted.Skip(keep).ToList();
        if (rest.Any(s => Math.Abs(s.Change) >= MinimumChange) || Math.Abs(rest.Sum(s => s.Change)) >= MinimumChange)
        {
            // Items that stay the same are no changes. Adding up their costs can leave a tiny difference.
            var count = rest.Count(s => Math.Abs(s.Change) > 1e-6);
            visible.Add(new WaterfallStep($"{OthersLabel} ({count})", rest.Sum(s => s.Change)));
        }

        return visible;
    }

    /// <summary>
    /// Returns the value at the left side of the chart. It is zero, unless the changes are so small compared to the
    /// totals that they would be hard to see.
    /// </summary>
    internal static double GetAxisStart(IReadOnlyCollection<double> levels)
    {
        var low = levels.Min();
        var high = levels.Max();
        if (low <= 0)
            return low;

        var range = high - low;
        return range <= 0 || range > 0.4 * high ? 0 : Math.Max(0, low - range / 2);
    }

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var steps = GetVisibleSteps();
        var levels = new List<double> { StartValue };
        foreach (var step in steps)
            levels.Add(levels[^1] + step.Change);
        levels[^1] = steps.Count == 0 ? levels[^1] : EndValue;

        var axisStart = GetAxisStart(levels);
        var axisEnd = Math.Max(levels.Max(), 0);
        var isCut = axisStart > 0;

        string FormatChange(double change) => (change > 0 ? "+" : "") + ValueFormatter(change);
        var values = steps.Select(s => FormatChange(s.Change)).Append(ValueFormatter(StartValue)).Append(ValueFormatter(EndValue));
        var valueWidth = values.Max(ChartText.GetWidth);
        var labelWidth = steps.Select(s => s.Label).Append(StartLabel).Append(EndLabel)
            .Max(l => ChartText.GetWidth(ChartText.Clean(l)));
        labelWidth = Math.Min(labelWidth, Math.Max(6, maxWidth / 3));
        var barWidth = Math.Max(0, maxWidth - labelWidth - valueWidth - 2 * Gap.Length);

        int X(double value) => axisEnd <= axisStart
            ? 0
            : (int)Math.Round(Math.Clamp((value - axisStart) / (axisEnd - axisStart), 0, 1) * barWidth);

        IEnumerable<Segment> Row(string label, string value, int from, int to, Style barStyle, char fill, bool isTotal)
        {
            var left = Math.Min(from, to);
            var length = Math.Abs(to - from);
            var bar = new string(fill, length);

            if (length == 0 && barWidth > 0 && !isTotal)
            {
                // Too small to draw: show where it is.
                left = Math.Min(left, barWidth - 1);
                bar = options.Unicode ? "│" : "|";
            }
            else if (isTotal && isCut && length > 3)
            {
                bar = (options.Unicode ? "█╱╱" : "#//") + bar[3..];
            }

            var textStyle = isTotal ? ChartColors.Bold : Style.Plain;
            yield return new Segment(ChartText.Fit(label, labelWidth, options.Unicode) + Gap, textStyle);
            yield return new Segment(new string(' ', left));
            yield return new Segment(bar, barStyle);
            yield return new Segment(new string(' ', Math.Max(0, barWidth - left - bar.Length)) + Gap);
            yield return new Segment(ChartText.Fit(value, valueWidth, options.Unicode, alignRight: true),
                isTotal ? textStyle : barStyle);
            yield return Segment.LineBreak;
        }

        var zero = X(0);
        var totalFill = options.Unicode ? '█' : '#';
        foreach (var segment in Row(StartLabel, ValueFormatter(StartValue), zero, X(StartValue), new Style(TotalColor), totalFill, true))
            yield return segment;

        for (var i = 0; i < steps.Count; i++)
        {
            var isIncrease = steps[i].Change >= 0;
            var fill = isIncrease
                ? options.Unicode ? '█' : '+'
                : options.Unicode ? options.HasFewColors() ? '▒' : '█' : '-';
            foreach (var segment in Row(steps[i].Label, FormatChange(steps[i].Change), X(levels[i]), X(levels[i + 1]),
                         new Style(isIncrease ? IncreaseColor : DecreaseColor), fill, false))
                yield return segment;
        }

        foreach (var segment in Row(EndLabel, ValueFormatter(EndValue), zero, X(EndValue), new Style(TotalColor), totalFill, true))
            yield return segment;

        if (isCut)
        {
            yield return new Segment(ChartText.Truncate(
                $"The bars do not start at zero, but at {ValueFormatter(axisStart)}.", maxWidth, options.Unicode), ChartColors.Dim);
            yield return Segment.LineBreak;
        }
    }
}
