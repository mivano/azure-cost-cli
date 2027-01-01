using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>
/// An item in a <see cref="Treemap"/>.
/// </summary>
/// <param name="Label">The label, as plain text (not markup).</param>
/// <param name="Value">The value that determines the size of the box.</param>
/// <param name="Color">The background color of the box, or null to use the palette of the treemap.</param>
/// <param name="Children">
/// The parts of the item, drawn inside its box when there is room. Their values should add up to the value of the item.
/// </param>
/// <param name="Detail">
/// An extra text to show next to the value, as plain text. The box always has room for it: items for which it does
/// not fit are combined with the other small items. Only a chart with a single box can be too small for it.
/// </param>
public sealed record TreemapItem(string Label, double Value, Color? Color = null, IReadOnlyList<TreemapItem>? Children = null, string? Detail = null);

/// <summary>
/// A renderable treemap: every item is a box, and the area of the box is proportional to its value.
/// Items that are too small to draw are combined into one box. If that box is too small as well,
/// they are listed on a line below the chart, so the sizes of the boxes stay correct.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class Treemap : Renderable
{
    // The smallest box that still shows something: two borders and two characters.
    private const int MinimumBoxWidth = 4;

    // A terminal cell is about twice as tall as it is wide.
    private const double CellAspectRatio = 2.0;

    /// <summary>Gets the items. Items without a positive, finite value are not drawn.</summary>
    public List<TreemapItem> Items { get; } = [];

    /// <summary>Gets or sets the width in cells, or null to use all available width.</summary>
    public int? Width { get; set; }

    /// <summary>Gets or sets the height in lines.</summary>
    public int Height { get; set; } = 16;

    /// <summary>Gets or sets the maximum number of boxes, including the combined one. Null or 0 means no maximum.</summary>
    public int? MaxItems { get; set; }

    /// <summary>Gets or sets the label of the box that combines the smallest items.</summary>
    public string OthersLabel { get; set; } = "Others";

    /// <summary>
    /// Gets or sets the background colors for items without their own color, from the largest item down.
    /// Colors are not repeated, as that would suggest that two items are related.
    /// The default order keeps neighbouring colors apart for people with color vision deficiency.
    /// </summary>
    public IReadOnlyList<Color> Palette { get; set; } =
    [
        new(51, 140, 237), // Blue
        new(231, 102, 36), // Orange
        new(0, 168, 136), // Aqua
        new(210, 142, 5), // Yellow
        new(226, 77, 139), // Magenta
        new(10, 172, 35), // Green
        new(152, 135, 239), // Violet
        new(235, 98, 99) // Red
    ];

    /// <summary>Gets or sets the background color for items after the palette runs out.</summary>
    public Color FallbackColor { get; set; } = new(92, 107, 124);

    /// <summary>Gets or sets the background color of the box that combines the smallest items.</summary>
    public Color OthersColor { get; set; } = new(82, 81, 78);

    /// <summary>
    /// Gets or sets a function that returns the color and the detail for the box that combines the given items.
    /// Without it, that box has the <see cref="OthersColor"/> and no detail.
    /// </summary>
    public Func<IReadOnlyList<TreemapItem>, (Color Color, string? Detail)>? DescribeOthers { get; set; }

    /// <summary>Gets or sets the formatter for values. It returns plain text, not markup.</summary>
    public Func<double, string> ValueFormatter { get; set; } = value => value.ToString("N2", CultureInfo.CurrentCulture);

    /// <summary>Gets or sets a value indicating whether to show the share of the total.</summary>
    public bool ShowPercentage { get; set; } = true;

    /// <inheritdoc/>
    protected override Measurement Measure(RenderOptions options, int maxWidth)
    {
        var width = Math.Min(Width ?? maxWidth, maxWidth);
        return new Measurement(width, width);
    }

    /// <inheritdoc/>
    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var width = Math.Min(Width ?? maxWidth, maxWidth);
        var items = Items.Where(i => i.Value > 0 && double.IsFinite(i.Value)).OrderByDescending(i => i.Value).ToList();
        if (width <= 0 || Height <= 0 || items.Count == 0)
            yield break;

        var total = items.Sum(i => i.Value);
        var canvas = new Canvas(width, Height);
        var (boxes, notDrawn) = Layout(items, width, Height);
        var paletteIndex = 0;
        foreach (var (item, box) in boxes)
        {
            var color = item.Color ?? (paletteIndex < Palette.Count ? Palette[paletteIndex++] : FallbackColor);
            if (!TryDrawChildren(canvas, item, box, color, total, options.Unicode))
                Draw(canvas, item, box, color, total, options.Unicode);
        }

        foreach (var segment in canvas.GetSegments())
            yield return segment;

        if (notDrawn != null)
        {
            var text = $"+ {notDrawn.Label}: {string.Join(", ", GetDetails(notDrawn, total))}";
            if (ChartText.GetWidth(text) > width)
                text = ChartText.Truncate($"+ {notDrawn.Label}", width, options.Unicode);
            yield return new Segment(text, new Style(decoration: Decoration.Dim));
            yield return Segment.LineBreak;
        }
    }

    /// <summary>
    /// Calculates the boxes. Combines the smallest items until every box is large enough to draw.
    /// Returns the combined item separately when even that is too small.
    /// </summary>
    internal (List<(TreemapItem Item, Box Box)> Boxes, TreemapItem? NotDrawn) Layout(
        IReadOnlyList<TreemapItem> sortedItems, int width, int height) => Layout(sortedItems, width, height, MaxItems);

    private (List<(TreemapItem Item, Box Box)> Boxes, TreemapItem? NotDrawn) Layout(
        IReadOnlyList<TreemapItem> sortedItems, int width, int height, int? maxItems)
    {
        var keep = sortedItems.Count;
        if (maxItems is > 0 && maxItems < keep)
            keep = maxItems.Value - 1;

        // No layout has more boxes than this, so do not try one for each of thousands of items.
        keep = Math.Min(keep, width * height / MinimumBoxWidth);

        for (; keep > 0; keep--)
        {
            var kept = sortedItems.Take(keep).ToList();
            var rest = Combine(sortedItems.Skip(keep).ToList());

            if (rest != null)
            {
                var all = kept.Append(rest).OrderByDescending(i => i.Value).ToList();
                if (TryLayout(all, width, height, out var withRest))
                    return (withRest, null);
            }

            // Only leave out the rest when it is smaller than everything that is drawn.
            if ((rest == null || rest.Value <= kept[^1].Value) && TryLayout(kept, width, height, out var withoutRest))
                return (withoutRest, rest);
        }

        var single = Combine(sortedItems)!;
        return ([(single, new Box(0, 0, width, height))], null);
    }

    private static bool TryLayout(List<TreemapItem> items, int width, int height, out List<(TreemapItem, Box)> result)
    {
        var boxes = Squarify(items, width, height);
        result = items.Zip(boxes).ToList();
        return result.All(r => r.Item2.Width >= MinimumBoxWidth && r.Item2.Height >= 1 && HasRoomForDetail(r.Item1, r.Item2));
    }

    // A detail needs a line below the label, and the box has a border on both sides.
    private static bool HasRoomForDetail(TreemapItem item, Box box) =>
        item.Detail == null || (box.Height >= 2 && box.Width - 2 >= ChartText.GetWidth(item.Detail));

    private TreemapItem? Combine(IReadOnlyList<TreemapItem> items)
    {
        if (items.Count <= 1)
            return items.FirstOrDefault();

        var (color, detail) = DescribeOthers?.Invoke(items) ?? (OthersColor, null);
        return new TreemapItem(OthersLabel, items.Sum(i => i.Value), color, Detail: detail);
    }

    /// <summary>
    /// The squarified treemap algorithm (Bruls, Huizing and Van Wijk): fills the shortest side row by row,
    /// and starts a new row when adding an item would make the boxes in the row less square.
    /// </summary>
    private static List<Box> Squarify(IReadOnlyList<TreemapItem> items, int width, int height)
    {
        double x = 0, y = 0, w = width / CellAspectRatio, h = height;
        var scale = w * h / items.Sum(i => i.Value);
        var areas = items.Select(i => i.Value * scale).ToList();
        var boxes = new List<Box>(items.Count);

        for (var start = 0; start < areas.Count;)
        {
            var side = Math.Min(w, h);
            var sum = areas[start];
            var end = start + 1;
            while (end < areas.Count &&
                   WorstRatio(areas[start], areas[end], sum + areas[end], side) <= WorstRatio(areas[start], areas[end - 1], sum, side))
                sum += areas[end++];

            // The last row takes all remaining space, so rounding never leaves a gap.
            var isLast = end == areas.Count;
            var isColumn = w >= h;
            var thickness = isLast ? Math.Max(w, h) : sum / side;
            double position = 0;
            for (var i = start; i < end; i++)
            {
                var length = i == end - 1 ? side - position : areas[i] / sum * side;
                boxes.Add(isColumn
                    ? Box.Create(x, y + position, thickness, length)
                    : Box.Create(x + position, y, length, thickness));
                position += length;
            }

            if (isColumn)
            {
                x += thickness;
                w -= thickness;
            }
            else
            {
                y += thickness;
                h -= thickness;
            }

            start = end;
        }

        return boxes;
    }

    // The areas in a row are sorted, so only the largest and smallest can have the worst aspect ratio.
    private static double WorstRatio(double largest, double smallest, double sum, double side)
    {
        var factor = side * side / (sum * sum);
        return Math.Max(factor * largest, 1 / (factor * smallest));
    }

    /// <summary>Draws a title with the children below it, all in the color of the item. Returns false without enough room.</summary>
    private bool TryDrawChildren(Canvas canvas, TreemapItem item, Box box, Color background, double total, bool unicode)
    {
        var children = item.Children?.Where(i => i.Value > 0 && double.IsFinite(i.Value)).OrderByDescending(i => i.Value).ToList();
        if (children == null || children.Count < 2 || box.Width < 16 || box.Height < 4)
            return false;

        var (boxes, notDrawn) = Layout(children, box.Width, box.Height - 1, null);
        if (boxes.Count < 2)
            return false;

        // The title has the opposite colors of the boxes, so it stands out.
        var titleStyle = new Style(background, ChartText.GetReadableForeground(background), Decoration.Bold);
        canvas.Fill(box with { Bottom = box.Top + 1 }, titleStyle);
        var details = string.Join(", ", GetDetails(item, total));
        if (notDrawn != null)
            details += $" (+ {notDrawn.Label}: {ValueFormatter(notDrawn.Value)})";
        var width = box.Width - 2;
        var label = ChartText.Clean(item.Label);
        if (ChartText.GetWidth($"{label}: {details}") <= width)
            label += $": {details}";
        else if (ChartText.GetWidth($"{label}: {ValueFormatter(item.Value)}") <= width)
            label += $": {ValueFormatter(item.Value)}";
        else if (ShowPercentage && ChartText.GetWidth($"{label}: {item.Value / total:P1}") <= width)
            label += $": {(item.Value / total).ToString("P1", CultureInfo.CurrentCulture)}";
        canvas.Write(box.Left + 1, box.Top, ChartText.Truncate(label, width, unicode), titleStyle);

        foreach (var (child, childBox) in boxes)
        {
            Draw(canvas, child, new Box(box.Left + childBox.Left, box.Top + 1 + childBox.Top,
                box.Left + childBox.Right, box.Top + 1 + childBox.Bottom), background, total, unicode);
        }

        return true;
    }

    private void Draw(Canvas canvas, TreemapItem item, Box box, Color background, double total, bool unicode)
    {
        var foreground = ChartText.GetReadableForeground(background);
        var textStyle = new Style(foreground, background);
        var borderStyle = new Style(foreground.Blend(background, 0.5f), background);

        canvas.Fill(box, textStyle);

        // Low boxes only get borders on the sides, to keep room for the label.
        var hasSides = box.Width >= 3;
        var hasTopAndBottom = hasSides && box.Height >= (item.Detail == null ? 3 : 4);
        if (hasSides)
            canvas.DrawBorder(box, borderStyle, hasTopAndBottom, BoxBorder.Square.GetSafeBorder(!unicode));

        var left = box.Left + (hasSides ? 1 : 0);
        var top = box.Top + (hasTopAndBottom ? 1 : 0);
        var width = box.Width - (hasSides ? 2 : 0);
        var height = box.Height - (hasTopAndBottom ? 2 : 0);

        // Numbers are left out when they do not fit, as a shortened number is misleading.
        var details = GetDetails(item, total).Where(d => ChartText.GetWidth(d) <= width).ToList();
        if (item.Detail != null && details.Count > 1)
        {
            // Put everything on one line when possible. Otherwise the detail goes first, as the size already shows the value.
            var joined = string.Join("  ", details);
            if (ChartText.GetWidth(joined) <= width)
                details = [joined];
            else if (height - 1 < details.Count)
                details = [item.Detail];
        }

        var labelLines = Wrap(item.Label, width, Math.Max(1, height - details.Count), unicode);

        var line = top;
        foreach (var text in labelLines)
            canvas.Write(left, line++, text, new Style(foreground, background, Decoration.Bold));
        foreach (var text in details.Take(top + height - line))
            canvas.Write(left, line++, text, textStyle);
    }

    private IEnumerable<string> GetDetails(TreemapItem item, double total)
    {
        yield return ValueFormatter(item.Value);
        if (ShowPercentage)
            yield return (item.Value / total).ToString("P1", CultureInfo.CurrentCulture);
        if (item.Detail != null)
            yield return item.Detail;
    }

    /// <summary>Wraps at spaces. The last line is shortened when the text does not fit.</summary>
    private static List<string> Wrap(string text, int width, int maxLines, bool unicode)
    {
        var words = new Queue<string>(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var lines = new List<string>();
        while (words.Count > 0)
        {
            if (lines.Count == maxLines - 1)
            {
                lines.Add(ChartText.Truncate(string.Join(' ', words), width, unicode));
                break;
            }

            var line = words.Dequeue();
            while (words.Count > 0 && ChartText.GetWidth($"{line} {words.Peek()}") <= width)
                line += " " + words.Dequeue();
            lines.Add(ChartText.Truncate(line, width, unicode));
        }

        return lines;
    }

    /// <summary>A box in terminal cells. Right and Bottom are exclusive.</summary>
    internal readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;

        // Rounding the edges, rather than the sizes, makes neighbouring boxes fit without gaps or overlap.
        public static Box Create(double x, double y, double width, double height) => new(
            Round(x * CellAspectRatio), Round(y), Round((x + width) * CellAspectRatio), Round(y + height));

        // The small offset hides floating point noise around .5, so shared edges always round the same way.
        private static int Round(double value) => (int)Math.Floor(value + 0.5 + 1e-9);
    }

    /// <summary>A grid of styled cells.</summary>
    private sealed class Canvas(int width, int height)
    {
        private readonly (string Text, Style Style)[,] _cells = new (string, Style)[height, width];

        public void Fill(Box box, Style style)
        {
            for (var y = box.Top; y < box.Bottom; y++)
            for (var x = box.Left; x < box.Right; x++)
                _cells[y, x] = (" ", style);
        }

        public void DrawBorder(Box box, Style style, bool topAndBottom, BoxBorder border)
        {
            for (var y = box.Top; y < box.Bottom; y++)
            {
                _cells[y, box.Left] = (border.GetPart(BoxBorderPart.Left), style);
                _cells[y, box.Right - 1] = (border.GetPart(BoxBorderPart.Right), style);
            }

            if (!topAndBottom)
                return;

            for (var x = box.Left; x < box.Right; x++)
            {
                _cells[box.Top, x] = (border.GetPart(BoxBorderPart.Top), style);
                _cells[box.Bottom - 1, x] = (border.GetPart(BoxBorderPart.Bottom), style);
            }

            _cells[box.Top, box.Left] = (border.GetPart(BoxBorderPart.TopLeft), style);
            _cells[box.Top, box.Right - 1] = (border.GetPart(BoxBorderPart.TopRight), style);
            _cells[box.Bottom - 1, box.Left] = (border.GetPart(BoxBorderPart.BottomLeft), style);
            _cells[box.Bottom - 1, box.Right - 1] = (border.GetPart(BoxBorderPart.BottomRight), style);
        }

        public void Write(int x, int y, string text, Style style)
        {
            foreach (var element in ChartText.GetTextElements(text))
            {
                var elementWidth = ChartText.GetWidth(element);
                if (elementWidth == 0 || element.Any(char.IsControl))
                    continue;

                _cells[y, x] = (element, style);

                // A wide character covers the next cell too.
                for (var i = 1; i < elementWidth; i++)
                    _cells[y, x + i] = ("", style);
                x += elementWidth;
            }
        }

        public IEnumerable<Segment> GetSegments()
        {
            var text = new StringBuilder();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    text.Append(_cells[y, x].Text ?? " ");
                    if (x + 1 < width && _cells[y, x].Style.Equals(_cells[y, x + 1].Style))
                        continue;

                    yield return new Segment(text.ToString(), _cells[y, x].Style);
                    text.Clear();
                }

                yield return Segment.LineBreak;
            }
        }
    }
}
