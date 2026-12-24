using System.Globalization;

namespace Takupoke.Core;

public enum CalendarFrequency { Daily, Weekly, Monthly, Yearly }

/// <summary>A repetition of an iCalendar event (RFC 5545), evaluated in the event's own local time.
/// Rules that repeat within a day are not supported.</summary>
public sealed class CalendarRecurrence
{
    private readonly record struct WeekdayRule(int Ordinal, DayOfWeek Day);
    /// <summary>The most periods one evaluation may visit, so that a broken file cannot stop the app.</summary>
    public const int MaximumPeriods = 200_000;

    private CalendarFrequency _frequency;
    private int _interval = 1;
    private int? _count;
    private DayOfWeek _weekStart = DayOfWeek.Monday;
    private int[] _months = [], _weeks = [], _yearDays = [], _monthDays = [], _positions = [];
    private WeekdayRule[] _days = [];
    /// <summary>The raw end of the repetition. Its meaning depends on the event's time zone.</summary>
    public string? Until { get; private set; }

    /// <exception cref="FormatException">The rule is broken or not supported.</exception>
    public static CalendarRecurrence Parse(string value, DateTime start)
    {
        var rule = new CalendarRecurrence(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var frequency = false;
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=');
            if (split <= 0 || !seen.Add(part[..split])) throw new FormatException("Broken recurrence rule.");
            var text = part[(split + 1)..].Trim();
            switch (part[..split].ToUpperInvariant())
            {
                case "FREQ":
                    rule._frequency = text.ToUpperInvariant() switch { "DAILY" => CalendarFrequency.Daily, "WEEKLY" => CalendarFrequency.Weekly,
                        "MONTHLY" => CalendarFrequency.Monthly, "YEARLY" => CalendarFrequency.Yearly, _ => throw new FormatException("Unsupported frequency.") };
                    frequency = true; break;
                case "INTERVAL": rule._interval = Number(text, 1, 100_000); break;
                case "COUNT": rule._count = Number(text, 1, int.MaxValue); break;
                case "UNTIL": rule.Until = text; break;
                case "WKST": rule._weekStart = Weekday(text); break;
                case "BYMONTH": rule._months = Numbers(text, 1, 12); break;
                case "BYWEEKNO": rule._weeks = Numbers(text, -53, 53, zero: false); break;
                case "BYYEARDAY": rule._yearDays = Numbers(text, -366, 366, zero: false); break;
                case "BYMONTHDAY": rule._monthDays = Numbers(text, -31, 31, zero: false); break;
                case "BYSETPOS": rule._positions = Numbers(text, -366, 366, zero: false); break;
                case "BYDAY":
                    rule._days = text.Split(',').Select(item =>
                    {
                        item = item.Trim();
                        if (item.Length < 2) throw new FormatException("Broken weekday.");
                        return new WeekdayRule(item.Length == 2 ? 0 : Number(item[..^2], -53, 53, zero: false), Weekday(item[^2..]));
                    }).ToArray(); break;
                // The time always comes from the start, so other times of day cannot be shown.
                case "BYHOUR": Same(text, start.Hour); break;
                case "BYMINUTE": Same(text, start.Minute); break;
                case "BYSECOND": Same(text, start.Second); break;
                case "RSCALE" when text.Equals("GREGORIAN", StringComparison.OrdinalIgnoreCase): break;
                case "SKIP" when text.Equals("OMIT", StringComparison.OrdinalIgnoreCase): break;
                default: throw new FormatException("Unsupported recurrence part.");
            }
        }
        if (!frequency || rule._count is not null && rule.Until is not null) throw new FormatException("Broken recurrence rule.");
        if (rule._weeks.Length > 0 && rule._frequency != CalendarFrequency.Yearly || rule._yearDays.Length > 0 && (rule._frequency is CalendarFrequency.Weekly or CalendarFrequency.Monthly)
            || rule._monthDays.Length > 0 && rule._frequency == CalendarFrequency.Weekly
            || rule._days.Any(day => day.Ordinal != 0) && (rule._frequency is CalendarFrequency.Daily or CalendarFrequency.Weekly || rule._weeks.Length > 0))
            throw new FormatException("Unsupported recurrence combination.");
        return rule;
    }

    /// <summary>The local starts in order, from the event's own start. It always comes first, also when the rule would not include it.</summary>
    /// <param name="from">Earlier starts may be left out.</param>
    /// <param name="to">No start after this is returned.</param>
    /// <param name="ended">Whether a start is after the end of the repetition.</param>
    /// <exception cref="FormatException">The rule needs too many periods.</exception>
    public IEnumerable<DateTime> Starts(DateTime start, DateTime from, DateTime to, Func<DateTime, bool> ended)
    {
        if (start > to || ended(start)) yield break;
        yield return start;
        var made = 1;
        if (made >= _count) yield break;
        var first = _count is null && from > start ? Math.Max(0, PeriodOf(start, from) - 1) : 0;
        for (var period = first; ; period++)
        {
            if (period - first > MaximumPeriods) throw new FormatException("Recurrence is too long.");
            if (PeriodStart(start, period) is not { } opening || opening > to) yield break;
            foreach (var day in Days(start, opening))
            {
                DateTime value;
                try { value = day.ToDateTime(TimeOnly.FromDateTime(start)); } catch (ArgumentOutOfRangeException) { yield break; }
                if (value <= start) continue;
                if (value > to || ended(value)) yield break;
                yield return value;
                if (++made >= _count) yield break;
            }
        }
    }

    private int PeriodOf(DateTime start, DateTime value) => (int)(_frequency switch
    {
        CalendarFrequency.Daily => (value.Date - start.Date).TotalDays,
        CalendarFrequency.Weekly => Math.Floor((value.Date - WeekStart(start.Date)).TotalDays / 7),
        CalendarFrequency.Monthly => (value.Year - start.Year) * 12 + value.Month - start.Month,
        _ => value.Year - start.Year
    } / _interval);
    private DateTime WeekStart(DateTime day)
    {
        var back = ((int)day.DayOfWeek - (int)_weekStart + 7) % 7;
        return day - DateTime.MinValue < TimeSpan.FromDays(back) ? DateTime.MinValue : day.AddDays(-back);
    }
    /// <summary>The first day of a period; null past the calendar's end.</summary>
    private DateTime? PeriodStart(DateTime start, long period)
    {
        try
        {
            var steps = checked((int)(period * _interval));
            return _frequency switch
            {
                CalendarFrequency.Daily => start.Date.AddDays(steps),
                CalendarFrequency.Weekly => WeekStart(start.Date).AddDays(steps * 7.0),
                CalendarFrequency.Monthly => new DateTime(start.Year, start.Month, 1).AddMonths(steps),
                _ => new DateTime(start.Year, 1, 1).AddYears(steps)
            };
        }
        catch (Exception error) when (error is ArgumentOutOfRangeException or OverflowException) { return null; }
    }

    private IEnumerable<DateOnly> Days(DateTime start, DateTime opening)
    {
        var length = _frequency switch { CalendarFrequency.Daily => 1, CalendarFrequency.Weekly => 7,
            CalendarFrequency.Monthly => DateTime.DaysInMonth(opening.Year, opening.Month), _ => DateTime.IsLeapYear(opening.Year) ? 366 : 365 };
        var first = DateOnly.FromDateTime(opening);
        if (_frequency == CalendarFrequency.Monthly && _months.Length > 0 && !_months.Contains(first.Month)) return [];
        // What the rule leaves out comes from the start.
        var plain = _weeks.Length == 0 && _yearDays.Length == 0 && _monthDays.Length == 0 && _days.Length == 0;
        var months = _frequency == CalendarFrequency.Yearly && plain && _months.Length == 0 ? [start.Month] : _months;
        var monthDays = _frequency is CalendarFrequency.Monthly or CalendarFrequency.Yearly && plain ? [start.Day] : _monthDays;
        var weekdays = _days.Length == 0 && (_frequency == CalendarFrequency.Weekly || _weeks.Length > 0 && _monthDays.Length == 0 && _yearDays.Length == 0)
            ? [new WeekdayRule(0, start.DayOfWeek)] : _days;
        var days = new List<DateOnly>();
        for (var offset = 0; offset < length && first.DayNumber + offset <= DateOnly.MaxValue.DayNumber; offset++)
        {
            var day = first.AddDays(offset); var monthLength = DateTime.DaysInMonth(day.Year, day.Month); var yearLength = DateTime.IsLeapYear(day.Year) ? 366 : 365;
            if (months.Length > 0 && !months.Contains(day.Month)
                || monthDays.Length > 0 && !monthDays.Contains(day.Day) && !monthDays.Contains(day.Day - monthLength - 1)
                || _yearDays.Length > 0 && !_yearDays.Contains(day.DayOfYear) && !_yearDays.Contains(day.DayOfYear - yearLength - 1)
                || _weeks.Length > 0 && !InWeek(day)) continue;
            var inYear = _frequency == CalendarFrequency.Yearly && _months.Length == 0;
            var (index, size) = inYear ? (day.DayOfYear, yearLength) : (day.Day, monthLength);
            if (weekdays.Length > 0 && !weekdays.Any(rule => rule.Day == day.DayOfWeek
                && (rule.Ordinal == 0 || rule.Ordinal == (index - 1) / 7 + 1 || rule.Ordinal == -((size - index) / 7 + 1)))) continue;
            days.Add(day);
        }
        if (_positions.Length == 0) return days;
        return _positions.Select(position => position > 0 ? position - 1 : days.Count + position).Where(index => index >= 0 && index < days.Count)
            .Distinct().Order().Select(index => days[index]).ToArray();
    }
    /// <summary>Week 1 is the first with at least four days in the year.</summary>
    private bool InWeek(DateOnly day)
    {
        DateOnly FirstWeek(int year)
        {
            var fourth = new DateOnly(year, 1, 4);
            return fourth.AddDays(-(((int)fourth.DayOfWeek - (int)_weekStart + 7) % 7));
        }
        if (day.Year is <= 1 or >= 9999) return false;
        var year = day >= FirstWeek(day.Year + 1) ? day.Year + 1 : day < FirstWeek(day.Year) ? day.Year - 1 : day.Year;
        var opening = FirstWeek(year); var week = (day.DayNumber - opening.DayNumber) / 7 + 1;
        return _weeks.Contains(week) || _weeks.Contains(week - (FirstWeek(year + 1).DayNumber - opening.DayNumber) / 7 - 1);
    }

    private static int Number(string text, int minimum, int maximum, bool zero = true) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && value >= minimum && value <= maximum && (zero || value != 0)
            ? value : throw new FormatException("Broken number.");
    private static int[] Numbers(string text, int minimum, int maximum, bool zero = true) => text.Split(',').Select(item => Number(item.Trim(), minimum, maximum, zero)).ToArray();
    private static void Same(string text, int value) { if (Number(text, 0, 60) != value) throw new FormatException("Unsupported time of day."); }
    private static DayOfWeek Weekday(string text) => text.ToUpperInvariant() switch
    { "SU" => DayOfWeek.Sunday, "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => throw new FormatException("Broken weekday.") };
}
