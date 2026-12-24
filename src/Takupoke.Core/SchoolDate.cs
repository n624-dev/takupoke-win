using System.Globalization;

namespace Takupoke.Core;

public static class SchoolDate
{
    public static DateOnly InJapan(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(TimeSpan.FromHours(9)).DateTime);
    public static int SchoolYear(this DateOnly day) => day.Month >= 4 ? day.Year : day.Year - 1;
    public static int SchoolWeekday(this DateOnly day) => ((int)day.DayOfWeek + 6) % 7 + 1;
    public static DateOnly Monday(this DateOnly day) => day.AddDays(1 - day.SchoolWeekday());
    public static DateOnly DisplayWeekStart(this DateOnly day) => day.SchoolWeekday() >= 6 ? day.AddDays(8 - day.SchoolWeekday()) : day.Monday();
    public static DateTimeOffset AtJapanTime(this DateOnly day, int hour = 0, int minute = 0) =>
        new(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(9));
    public static string Iso(this DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    /// <summary>「2032年4月5日」</summary>
    public static string WithoutWeekday(this DateOnly day) => FormattableString.Invariant($"{day.Year}年{day.Month}月{day.Day}日");
    /// <summary>「2032年4月5日（月）」</summary>
    public static string Full(this DateOnly day) => day.WithoutWeekday() + "（" + "日月火水木金土"[(int)day.DayOfWeek] + "）";
    public static bool TryParse(string? value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
        && value == day.Iso();
}

public readonly record struct SchoolDateRange(DateOnly Start, DateOnly EndExclusive)
{
    public bool Contains(DateOnly day) => Start <= day && day < EndExclusive;
    public bool Overlaps(SchoolDateRange other) => Start < other.EndExclusive && other.Start < EndExclusive;
}
