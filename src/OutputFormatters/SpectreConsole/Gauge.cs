using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>A position on a <see cref="Gauge"/>, shown with an arrow and a label below the bar.</summary>
public sealed record GaugeMarker(string Label, double Value);

/// <summary>
/// A renderable bar that shows a value, an optional projection, and markers to compare them with.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class Gauge : Renderable
{
    public double Value { get; set; }
    public double? ProjectedValue { get; set; }

    /// <summary>Gets or sets the value of a full bar. The bar grows when one of the values is higher.</summary>
    public double Maximum { get; set; } = 100;

    public List<GaugeMarker> Markers { get; } = [];
    public Color Color { get; set; } = ChartColors.Blue;

    protected override Measurement Measure(RenderOptions options, int maxWidth) => new(maxWidth, maxWidth);

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var maximum = Math.Max(Math.Max(Maximum, Value), ProjectedValue ?? 0);
        if (maximum <= 0 || !double.IsFinite(maximum) || maxWidth <= 0)
            yield break;

        int X(double value) => (int)Math.Round(Math.Clamp(value / maximum, 0, 1) * maxWidth);

        var filled = Value > 0 ? Math.Max(1, X(Value)) : 0;
        var projected = Math.Max(0, X(ProjectedValue ?? 0) - filled);
        yield return new Segment(new string(options.Unicode ? '█' : '#', filled), new Style(Color));
        yield return new Segment(new string(options.Unicode ? '▒' : ':', projected), new Style(Color));
        yield return new Segment(new string(options.Unicode ? '░' : '.', maxWidth - filled - projected), ChartColors.Dim);
        yield return Segment.LineBreak;

        // Labels that would overlap go to a next line.
        var lines = new List<string>();
        foreach (var marker in Markers.OrderBy(m => m.Value))
        {
            var position = Math.Clamp(X(marker.Value) - 1, 0, maxWidth - 1);
            var arrow = options.Unicode ? "▲" : "^";
            var label = ChartText.Clean(marker.Label);
            var fitsRight = position + 2 + ChartText.GetWidth(label) <= maxWidth;
            var text = fitsRight ? $"{arrow} {label}" : $"{label} {arrow}";
            var start = fitsRight ? position : Math.Max(0, position + 1 - ChartText.GetWidth(text));

            var index = lines.FindIndex(l => ChartText.GetWidth(l) + 2 <= start);
            if (index < 0)
            {
                lines.Add("");
                index = lines.Count - 1;
            }

            lines[index] += new string(' ', start - ChartText.GetWidth(lines[index])) + text;
        }

        foreach (var line in lines)
        {
            yield return new Segment(ChartText.Truncate(line, maxWidth, options.Unicode));
            yield return Segment.LineBreak;
        }
    }
}
