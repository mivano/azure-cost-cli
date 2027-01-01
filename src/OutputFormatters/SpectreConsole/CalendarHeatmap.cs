using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureCostCli.OutputFormatters.SpectreConsole;

/// <summary>
/// A renderable calendar with a column per week and a row per weekday. The shade shows the value of the day.
/// Days without a positive value have no shade. Long periods continue on a next block.
/// This class only depends on Spectre.Console, so it can be reused for any kind of data.
/// </summary>
public sealed class CalendarHeatmap : Renderable
{
    private const int CellWidth = 4;

    public Dictionary<DateOnly, double> Values { get; } = [];

    /// <summary>Gets or sets the formatter for values. It returns plain text, not markup.</summary>
    public Func<double, string> ValueFormatter { get; set; } = value => value.ToString("N2", CultureInfo.CurrentCulture);

    protected override Measurement Measure(RenderOptions options, int maxWidth) => new(maxWidth, maxWidth);

    protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        if (Values.Count == 0)
            yield break;

        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        var first = Values.Keys.Min();
        var last = Values.Keys.Max();
        var positive = Values.Values.Where(v => v > 0).DefaultIfEmpty().ToList();
        var (min, max) = (positive.Min(), positive.Max());

        var weekdays = Enumerable.Range(0, 7).Select(i => (DayOfWeek)(((int)format.FirstDayOfWeek + i) % 7)).ToList();
        var labelWidth = weekdays.Max(d => ChartText.GetWidth(format.GetAbbreviatedDayName(d)));
        var start = first.AddDays(-weekdays.IndexOf(first.DayOfWeek));
        var weeks = (last.DayNumber - start.DayNumber) / 7 + 1;
        var weeksPerBlock = Math.Max(1, (maxWidth - labelWidth) / (CellWidth + 1));

        for (var block = 0; block < weeks; block += weeksPerBlock)
        {
            if (block > 0)
                yield return Segment.LineBreak;

            var blockWeeks = Enumerable.Range(block, Math.Min(weeksPerBlock, weeks - block)).ToList();

            // Name the month above the week in which it starts. When that is the first week of the chart, name it above
            // the second week, as the first one has the name of the month before. A single week gets both names.
            yield return new Segment(new string(' ', labelWidth));
            var isOneWeekOfTwoMonths = weeks == 1 && first.Month != last.Month;
            if (isOneWeekOfTwoMonths)
            {
                var names = $"{format.GetAbbreviatedMonthName(first.Month)}/{format.GetAbbreviatedMonthName(last.Month)}";
                yield return new Segment(" " + ChartText.Truncate(names, Math.Max(CellWidth, maxWidth - labelWidth - 1), options.Unicode), ChartColors.Bold);
            }

            foreach (var week in isOneWeekOfTwoMonths ? [] : blockWeeks)
            {
                var days = Enumerable.Range(0, 7).Select(i => start.AddDays(week * 7 + i)).Where(d => d >= first && d <= last).ToList();
                var month = week == 0
                    ? first.Month
                    : days.Where(d => d.Day == 1 || week == block || (week == 1 && d.Month != first.Month)).Select(d => (int?)d.Month).LastOrDefault();
                var name = month == null ? "" : format.GetAbbreviatedMonthName(month.Value);
                yield return new Segment(" " + ChartText.Fit(name, CellWidth, options.Unicode), ChartColors.Bold);
            }

            yield return Segment.LineBreak;

            for (var row = 0; row < 7; row++)
            {
                yield return new Segment(ChartText.Fit(format.GetAbbreviatedDayName(weekdays[row]), labelWidth, options.Unicode), ChartColors.Dim);
                foreach (var week in blockWeeks)
                {
                    var date = start.AddDays(week * 7 + row);
                    yield return new Segment(" ");
                    if (date < first || date > last)
                        yield return new Segment(new string(' ', CellWidth));
                    else if (Values.GetValueOrDefault(date) is var value && value > 0)
                        yield return ColorScale.GetCell($" {date.Day,2} ", ColorScale.GetLevel(value, min, max), options);
                    else
                        yield return new Segment($" {date.Day,2} ", ChartColors.Dim);
                }

                yield return Segment.LineBreak;
            }
        }

        if (max > 0)
        {
            yield return Segment.LineBreak;
            foreach (var segment in ColorScale.GetLegend(ValueFormatter(min), ValueFormatter(max), maxWidth, options))
                yield return segment;
        }
    }
}
