using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>
/// A renderable trend on one line, for example in a table cell. The scale starts at zero, and zero shows as a dot.
/// Values are averaged when there are more than fit.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class Sparkline(IReadOnlyList<double> values) : Renderable
{
    /// <summary>Gets or sets the number of values that belong together, such as 7 for days, when values are averaged.</summary>
    public int GroupSize { get; set; } = 1;

    /// <summary>Gets or sets the maximum width in cells.</summary>
    public int MaxWidth { get; set; } = 60;

    /// <summary>Gets or sets the index of a value to show in another color.</summary>
    public int? HighlightIndex { get; set; }

    public Color Color { get; set; } = ChartColors.Blue;
    public Color HighlightColor { get; set; } = ChartColors.Red;

    protected override Measurement Measure(RenderOptions options, int maxWidth)
    {
        var width = ChartText.Average(values, Math.Min(MaxWidth, maxWidth), GroupSize).Values.Count;
        return new Measurement(width, width);
    }

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var (points, groupSize) = ChartText.Average(values, Math.Min(MaxWidth, maxWidth), GroupSize);
        if (points.Count == 0)
            yield break;

        var glyphs = options.Unicode ? "▁▂▃▄▅▆▇█" : ".:-=+*%#";
        var min = Math.Min(0, points.Min());
        var max = points.Max();

        for (var i = 0; i < points.Count; i++)
        {
            var isHighlighted = HighlightIndex / groupSize == i;
            var style = new Style(isHighlighted ? HighlightColor : Color, decoration: isHighlighted ? Decoration.Bold : null);
            if (points[i] == 0)
            {
                yield return new Segment(options.Unicode ? "·" : "_", isHighlighted ? style : ChartColors.Dim);
                continue;
            }

            var level = max <= min ? 0 : (int)Math.Ceiling((points[i] - min) / (max - min) * glyphs.Length) - 1;
            yield return new Segment(glyphs[Math.Clamp(level, 0, glyphs.Length - 1)].ToString(), style);
        }
    }
}
