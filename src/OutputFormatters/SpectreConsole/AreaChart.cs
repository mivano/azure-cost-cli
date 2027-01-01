using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>A point in an <see cref="AreaChart"/>. Projected points have another color.</summary>
public sealed record AreaChartPoint(string Label, double Value, bool IsProjected = false);

/// <summary>A horizontal line in an <see cref="AreaChart"/>, such as a target or a limit.</summary>
public sealed record AreaChartLine(string Label, double Value);

/// <summary>
/// A renderable area chart with an axis that starts at zero, an optional projection, and horizontal lines.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class AreaChart : Renderable
{
    private const int TickCount = 4;

    public List<AreaChartPoint> Points { get; } = [];
    public List<AreaChartLine> Lines { get; } = [];

    /// <summary>Gets or sets the height of the area in lines.</summary>
    public int Height { get; set; } = 14;

    public string ActualLabel { get; set; } = "Actual";
    public string ProjectedLabel { get; set; } = "Projected";
    public Color ActualColor { get; set; } = ChartColors.Blue;
    public Color ProjectedColor { get; set; } = ChartColors.LightBlue;
    public Color LineColor { get; set; } = ChartColors.Orange;

    protected override Measurement Measure(RenderOptions options, int maxWidth) => new(maxWidth, maxWidth);

    /// <summary>Returns a round distance between the values on the axis.</summary>
    internal static double GetTickSize(double max)
    {
        var rough = max / TickCount;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        return new[] { 1, 2, 2.5, 5, 10 }.First(m => m * magnitude >= rough * 0.999999) * magnitude;
    }

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var highest = Points.Select(p => p.Value).Concat(Lines.Select(l => l.Value)).DefaultIfEmpty().Max();
        if (Points.Count == 0 || highest <= 0 || !double.IsFinite(highest))
            yield break;

        var tick = GetTickSize(highest);
        var top = highest * 1.05;
        var tickFormat = tick >= 10 ? "N0" : "N2";
        var axisLabels = new Dictionary<int, string>();
        for (var value = 0.0; value <= top; value += tick)
            axisLabels.TryAdd(GetRow(value), value.ToString(tickFormat, CultureInfo.CurrentCulture));

        var axisWidth = axisLabels.Values.Max(l => l.Length);
        var plotWidth = Math.Max(1, maxWidth - axisWidth - 2);
        var width = Points.Count <= plotWidth ? plotWidth / Points.Count * Points.Count : plotWidth;
        // With more points than columns, every column shows the last point it covers.
        int PointAt(int x) => Points.Count <= width
            ? x / (width / Points.Count)
            : (int)((x + 1L) * Points.Count / width) - 1;

        var lines = Lines.OrderByDescending(l => l.Value).GroupBy(l => GetRow(l.Value))
            .ToDictionary(g => g.Key, g => $" {string.Join(" / ", g.Select(l => ChartText.Clean(l.Label)))} ");

        for (var row = 0; row < Height; row++)
        {
            yield return new Segment(axisLabels.GetValueOrDefault(row, "").PadLeft(axisWidth) + " ", ChartColors.Dim);
            yield return new Segment(options.Unicode ? axisLabels.ContainsKey(row) ? "┤" : "│" : "|", ChartColors.Dim);

            var isLine = lines.TryGetValue(row, out var lineLabel);
            var labelElements = isLine
                ? ChartText.GetTextElements(ChartText.Truncate(lineLabel!, Math.Max(0, width - 2), options.Unicode))
                    .Where(e => ChartText.GetWidth(e) > 0).ToList()
                : [];
            var labelIndex = 0;

            for (var x = 0; x < width; x++)
            {
                var point = Points[PointAt(x)];
                var color = point.IsProjected ? ProjectedColor : ActualColor;
                var eighths = Math.Clamp((int)Math.Round(point.Value / top * Height * 8) - (Height - 1 - row) * 8, 0, 8);

                if (isLine)
                {
                    var background = eighths == 8 && !options.HasFewColors() ? color : (Color?)null;
                    var foreground = background == null ? LineColor : ChartText.GetReadableForeground(background.Value);
                    var isLabel = x > 0 && labelIndex < labelElements.Count;
                    var element = isLabel ? labelElements[labelIndex++] : options.Unicode ? "─" : "-";
                    yield return new Segment(element, new Style(foreground, background, isLabel ? Decoration.Bold : null));
                    // A wide character also takes the next cell.
                    x += Math.Max(0, ChartText.GetWidth(element) - 1);
                    continue;
                }

                // A background color leaves no gaps between the lines, whatever the font.
                yield return eighths == 8 && !options.HasFewColors()
                    ? new Segment(" ", new Style(background: color))
                    : new Segment(GetGlyph(eighths, point.IsProjected, options), new Style(color));
            }

            yield return Segment.LineBreak;
        }

        // The horizontal axis, with a label for the points for which there is room.
        yield return new Segment(new string(' ', axisWidth + 1) + (options.Unicode ? "└" + new string('─', width) : "+" + new string('-', width)), ChartColors.Dim);
        yield return Segment.LineBreak;

        var labels = new StringBuilder();
        for (var x = 0; x < width; x++)
        {
            var label = Points[PointAt(x)].Label;
            var isStart = x == 0 || PointAt(x) != PointAt(x - 1);
            if (isStart && (x == 0 || x >= labels.Length + 3) && x + label.Length <= width)
                labels.Append(' ', x - labels.Length).Append(label);
        }

        yield return new Segment(new string(' ', axisWidth + 2) + labels, ChartColors.Dim);
        yield return Segment.LineBreak;

        if (Points.Any(p => p.IsProjected))
        {
            yield return new Segment(new string(' ', axisWidth + 2));
            yield return new Segment(GetGlyph(8, false, options), new Style(ActualColor));
            yield return new Segment($" {ActualLabel}   ");
            yield return new Segment(GetGlyph(8, true, options), new Style(ProjectedColor));
            yield return new Segment($" {ProjectedLabel}");
            yield return Segment.LineBreak;
        }

        int GetRow(double value) => Math.Clamp(Height - 1 - (int)Math.Floor(value / top * Height + 1e-9), 0, Height - 1);
    }

    private static string GetGlyph(int eighths, bool isProjected, RenderOptions options)
    {
        if (!options.Unicode)
            return eighths < 4 ? " " : isProjected ? ":" : "#";
        if (eighths == 8 && isProjected && options.HasFewColors())
            return "▒";
        return " ▁▂▃▄▅▆▇█"[eighths].ToString();
    }
}
