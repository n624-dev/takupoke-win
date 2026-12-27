using System.Globalization;

namespace Takupoke.Core;

/// <summary>
/// Every date and time the user sees: Japan time, Gregorian years and a 24-hour clock with a zero-padded hour.
/// Saved, sent and parsed dates do not use this.
/// </summary>
public static class DateText
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static string In(DateOnly day, string english) => day.ToString(english, English);
    /// <summary>「2032年4月5日」, "Apr 5, 2032"</summary>
    public static string Full(DateOnly day) => Localization.IsEnglish ? In(day, "MMM d, yyyy") : day.WithoutWeekday();
    /// <summary>A saved date (2032-04-05); any other text is shown as written.</summary>
    public static string Full(string iso) => SchoolDate.TryParse(iso, out var day) ? Full(day) : iso;
    /// <summary>「2032年4月5日（月）」, "Mon, Apr 5, 2032"</summary>
    public static string FullWithWeekday(DateOnly day) => Localization.IsEnglish ? In(day, "ddd, MMM d, yyyy") : Full(day) + "（" + Weekday(day) + "）";
    /// <summary>「4月5日」, "Apr 5"</summary>
    public static string MonthDay(DateOnly day) => Localization.IsEnglish ? In(day, "MMM d") : FormattableString.Invariant($"{day.Month}月{day.Day}日");
    /// <summary>「4月5日（月）」, "Mon, Apr 5"</summary>
    public static string MonthDayWithWeekday(DateOnly day) => Localization.IsEnglish ? In(day, "ddd, MMM d") : MonthDay(day) + "（" + Weekday(day) + "）";
    /// <summary>「4/5」, "4/5", for narrow columns</summary>
    public static string Numeric(DateOnly day) => FormattableString.Invariant($"{day.Month}/{day.Day}");
    /// <summary>「(月)」, "Mon", the line below <see cref="Numeric"/></summary>
    public static string NumericWeekday(DateOnly day) => Localization.IsEnglish ? Weekday(day) : "(" + Weekday(day) + ")";
    /// <summary>「月」, "Mon"</summary>
    public static string Weekday(DateOnly day) => Localization.IsEnglish ? In(day, "ddd") : "日月火水木金土"[(int)day.DayOfWeek].ToString();
    /// <summary>The same for a timetable column, 1 for Monday to 7 for Sunday.</summary>
    public static string Weekday(int schoolWeekday) => Weekday(new DateOnly(2032, 4, 4).AddDays(schoolWeekday));
    /// <summary>「月曜」, "Mon"</summary>
    public static string WeekdayName(int schoolWeekday) => Weekday(schoolWeekday) + (Localization.IsEnglish ? "" : "曜");
    public static string FullWeekday(int schoolWeekday) => Localization.IsEnglish
        ? In(new DateOnly(2032, 4, 4).AddDays(schoolWeekday), "dddd") : Trf($"{Weekday(schoolWeekday)}曜日");
    /// <summary>「2032年4月5日 08:05」, "Apr 5, 2032 at 08:05"</summary>
    public static string DateTime(DateTimeOffset instant)
    {
        var japan = instant.ToOffset(TimeSpan.FromHours(9));
        return Full(DateOnly.FromDateTime(japan.DateTime)) + Clock(japan.ToString("HH:mm", CultureInfo.InvariantCulture));
    }
    /// <summary>A saved 「2032/04/02 08:05」 or 「2032/04/02」, already in Japan time; any other text is shown as written.</summary>
    public static string Saved(string value) => value.Length >= 10 && SchoolDate.TryParse(value[..10].Replace('/', '-'), out var day)
        ? Full(day) + (value.Length > 10 ? Clock(value[10..].Trim()) : "") : value;
    private static string Clock(string clock) => (Localization.IsEnglish ? " at " : " ") + clock;
    /// <summary>「2032年4月5日〜9日」, "Apr 5, 2032 – Apr 9, 2032"; one day when both ends are the same.</summary>
    public static string Period(DateOnly start, DateOnly end) => start == end ? Full(start)
        : Localization.IsEnglish ? Full(start) + " – " + Full(end)
        : Full(start) + "〜" + (start.Year != end.Year ? Full(end) : start.Month != end.Month ? MonthDay(end)
            : end.Day.ToString(CultureInfo.InvariantCulture) + "日");
    public static string Period(string start, string end) => SchoolDate.TryParse(start, out var first) && SchoolDate.TryParse(end, out var last)
        ? Period(first, last) : start == end ? Full(start) : Full(start) + Range + Full(end);
    /// <summary>「08:50〜09:35」, "08:50–09:35"</summary>
    public static string Times(string start, string end) => start + Range + end;
    public static string Range => Localization.IsEnglish ? "–" : "〜";
}
