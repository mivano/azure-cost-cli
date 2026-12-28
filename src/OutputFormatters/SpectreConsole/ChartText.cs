using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>Helpers for charts that place text in terminal cells.</summary>
internal static class ChartText
{
    private const string PartialBlocks = " ▏▎▍▌▋▊▉";

    public static int GetWidth(string text) => new Segment(text).CellCount();

    /// <summary>Puts the text on one line, without control characters.</summary>
    public static string Clean(string? text) => string.Join(' ',
        new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string Truncate(string text, int width, bool unicode)
    {
        if (GetWidth(text) <= width)
            return text;
        if (width <= 0)
            return "";

        var ellipsis = unicode ? "…" : ".";
        var result = new StringBuilder();
        var used = GetWidth(ellipsis);
        foreach (var element in GetTextElements(text))
        {
            used += GetWidth(element);
            if (used > width)
                break;
            result.Append(element);
        }

        return result.Append(ellipsis).ToString();
    }

    /// <summary>Shortens or pads the text, so it takes exactly the given width.</summary>
    public static string Fit(string text, int width, bool unicode, bool alignRight = false)
    {
        var result = Truncate(Clean(text), width, unicode);
        var padding = new string(' ', Math.Max(0, width - GetWidth(result)));
        return alignRight ? padding + result : result + padding;
    }

    public static IEnumerable<string> GetTextElements(string text)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
            yield return enumerator.GetTextElement();
    }

    /// <summary>A horizontal bar. A value above zero always shows something.</summary>
    public static string Bar(double cells, int maxWidth, bool unicode)
    {
        if (cells <= 0 || maxWidth <= 0)
            return "";
        if (!unicode)
            return new string('#', Math.Clamp((int)Math.Round(cells), 1, maxWidth));

        var eighths = Math.Clamp((int)Math.Round(cells * 8), 1, maxWidth * 8);
        var bar = new string('█', eighths / 8);
        return eighths % 8 == 0 ? bar : bar + PartialBlocks[eighths % 8];
    }

    /// <summary>
    /// Whether there are too few colors to tell shades apart. Without ANSI support, such as when the output goes
    /// to a file, no colors are written at all, even when the terminal supports them.
    /// </summary>
    public static bool HasFewColors(this RenderOptions options) => !options.Ansi || options.ColorSystem < ColorSystem.EightBit;

    /// <summary>Returns black or white, whichever has the most contrast.</summary>
    public static Color GetReadableForeground(Color background)
    {
        // The point where black and white text have the same WCAG contrast.
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        var luminance = 0.2126 * Linear(background.R) + 0.7152 * Linear(background.G) + 0.0722 * Linear(background.B);
        return luminance > 0.179 ? Color.Black : Color.White;
    }

    /// <summary>
    /// Averages neighbouring values until at most <paramref name="maxCount"/> are left.
    /// The group size is a multiple of <paramref name="multiple"/>, for example 7 to always combine whole weeks.
    /// </summary>
    public static (List<double> Values, int GroupSize) Average(IReadOnlyList<double> values, int maxCount, int multiple)
    {
        if (values.Count <= maxCount || maxCount <= 0)
            return (values.ToList(), 1);

        var needed = (int)Math.Ceiling(values.Count / (double)maxCount);
        var size = (int)Math.Ceiling(needed / (double)multiple) * multiple;
        return (values.Chunk(size).Select(chunk => chunk.Average()).ToList(), size);
    }
}

/// <summary>The colors that the charts share.</summary>
internal static class ChartColors
{
    public static readonly Color Blue = new(51, 140, 237);
    public static readonly Color LightBlue = new(132, 185, 243);
    public static readonly Color Orange = new(231, 102, 36);
    public static readonly Color Aqua = new(0, 168, 136);
    public static readonly Color Yellow = new(210, 142, 5);
    public static readonly Color Red = new(235, 98, 99);
    public static readonly Color Gray = new(128, 137, 148);
    public static readonly Style Dim = new(decoration: Decoration.Dim);
    public static readonly Style Bold = new(decoration: Decoration.Bold);
}

/// <summary>
/// Colors for a change: blue for a decrease, gray for about the same, and red for an increase. Red and blue stay apart
/// for people with color vision deficiency. The steps are equally large on both sides, and visible on dark and light terminals.
/// </summary>
internal static class ChangeScale
{
    // The color is based on the percentage, and is at its strongest from 50%. Without a cap, one item that grew
    // tenfold would make all other changes look gray. A cap of 100% would leave blue pale, as costs that fall
    // by 100% have no box. The size of the box keeps a large percentage of a small amount modest.
    private static readonly double[] Thresholds = [0.05, 0.25, 0.5];

    private static readonly Color[] Decreases = [new(110, 134, 171), new(66, 120, 196), new(10, 92, 205)];
    private static readonly Color[] Increases = [new(175, 121, 117), new(193, 86, 83), new(205, 28, 45)];

    public static readonly Color Same = new(150, 150, 150);

    /// <summary>Returns the color for a change, where 0.1 is an increase of 10%.</summary>
    public static Color GetColor(double change)
    {
        var level = Thresholds.Count(t => Math.Abs(change) >= t);
        return level == 0 ? Same : (change < 0 ? Decreases : Increases)[level - 1];
    }

    /// <summary>The text in every cell is the change from which its color is used.</summary>
    public static IRenderable GetLegend(int maxWidth, IReadOnlyCapabilities capabilities)
    {
        if (!capabilities.Ansi || capabilities.ColorSystem == ColorSystem.NoColors)
            return new Text("Size: costs in the target period. Text: change since the source.", ChartColors.Dim);

        var legend = new Paragraph().Append("Lower ", ChartColors.Dim);
        foreach (var change in Thresholds.Reverse().Select(t => -t).Append(0).Concat(Thresholds))
        {
            var color = GetColor(change);
            legend.Append(change == 0 ? " same " : $" {change.ToString("+0%;-0%", CultureInfo.CurrentCulture)} ",
                new Style(ChartText.GetReadableForeground(color), color));
        }

        legend.Append(" Higher", ChartColors.Dim);
        // With 16 colors, the shades cannot be told apart.
        return legend.Length <= maxWidth && capabilities.ColorSystem >= ColorSystem.EightBit
            ? legend
            : new Text("Blue: lower, gray: about the same, red: higher.", ChartColors.Dim);
    }
}

/// <summary>Shades of one color for a heatmap, from low to high.</summary>
internal static class ColorScale
{
    private static readonly Color[] Colors =
        [new(15, 74, 150), new(27, 100, 190), new(51, 140, 237), new(132, 185, 243), new(204, 227, 253)];

    public static int Count => Colors.Length;

    public static int GetLevel(double value, double min, double max) =>
        max <= min ? Count / 2 : Math.Clamp((int)((value - min) / (max - min) * Count), 0, Count - 1);

    /// <summary>A cell with a background color. With few colors, characters show the level instead.</summary>
    public static Segment GetCell(string text, int level, RenderOptions options)
    {
        if (!options.HasFewColors())
            return new Segment(text, new Style(ChartText.GetReadableForeground(Colors[level]), Colors[level]));

        var glyph = (options.Unicode ? "·░▒▓█" : ".:+*#")[level];
        var trimmed = text.TrimEnd();
        return new Segment(trimmed + new string(glyph, text.Length - trimmed.Length));
    }

    public static IEnumerable<Segment> GetLegend(string low, string high, int maxWidth, RenderOptions options)
    {
        // Narrow terminals get smaller cells, or no legend at all.
        var cellWidth = Math.Min(2, (maxWidth - ChartText.GetWidth(low) - ChartText.GetWidth(high) - 2) / Count);
        if (cellWidth < 1)
            yield break;

        yield return new Segment(low + " ", ChartColors.Dim);
        for (var level = 0; level < Count; level++)
            yield return GetCell(new string(' ', cellWidth), level, options);
        yield return new Segment(" " + high, ChartColors.Dim);
        yield return Segment.LineBreak;
    }
}
