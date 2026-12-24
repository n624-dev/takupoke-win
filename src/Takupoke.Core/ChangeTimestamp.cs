using System.Globalization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>A row's own update date, in Japan time. The time is shown only when the source has one.</summary>
public sealed record ChangeTimestamp(string Display, bool HasTime)
{
    public static ChangeTimestamp? Parse(string value)
    {
        var input = ChangeNormalizer.Text(value);
        var date = Regex.Match(input, @"^[0-9]{4}(?:[/-][0-9]{1,2}[/-][0-9]{1,2}|年[0-9]{1,2}月[0-9]{1,2}日)");
        if (!date.Success) return null;
        string day;
        try { day = ChangeNormalizer.Date(date.Value, null); } catch (ChangeParseException) { return null; }
        var suffix = input[date.Length..];
        if (suffix.Length == 0) return new(day.Replace('-', '/'), false);
        var clock = Regex.Match(suffix, @"^[T ]((?:[01][0-9]|2[0-3]):[0-5][0-9])(:[0-5][0-9])?(?:\.[0-9]{1,9})?(Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?$");
        if (!clock.Success || Regex.IsMatch(suffix, @"^[T ][0-9]{2}:[0-9]{2}\.")) return null;
        var zone = clock.Groups[3].Success ? clock.Groups[3].Value : "+09:00";
        return DateTimeOffset.TryParseExact(day + "T" + clock.Groups[1].Value + (clock.Groups[2].Success ? clock.Groups[2].Value : ":00") + (zone == "Z" ? "+00:00" : zone),
            "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant) ? new(Japan(instant), true) : null;
    }
    public static string Japan(DateTimeOffset instant) => instant.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
    public static ChangeTimestamp? Serial(string value, bool clock, bool uses1904 = false)
    {
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var days) || !double.IsFinite(days) || days < 0) return null;
        string day;
        try { day = ChangeNormalizer.Date(uses1904 ? ChangeNormalizer.From1904(value) ?? value : value, null); } catch (ChangeParseException) { return null; }
        var minute = Math.Min(1439, (int)Math.Floor((days - Math.Floor(days)) * 1440 + 0.0000001));
        return new(day.Replace('-', '/') + (clock ? FormattableString.Invariant($" {minute / 60:D2}:{minute % 60:D2}") : ""), clock);
    }
    /// <summary>「2032/04/02 08:05」 as 「2032年4月2日 08:05」, the form used for every date and time in the app.</summary>
    public static string Readable(string display) => DateText.Saved(display);
    public static string Readable(DateTimeOffset instant) => Readable(Japan(instant));
}
