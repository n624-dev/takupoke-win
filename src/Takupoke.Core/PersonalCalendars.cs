using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>A calendar that the user registered: a shared address or a file on this PC.</summary>
public sealed record PersonalCalendar(Guid Id, string Name)
{
    public const int MaximumName = 60;
    /// <summary>Anyone who knows the address can read the calendar, so it is only stored encrypted and never shown again.</summary>
    public string? Address { get; init => field = value == "" ? null : value; }
    public string? File { get; init => field = value == "" ? null : value; }
    public string Color { get; init; } = OwnColor;
    /// <summary>A hidden calendar is neither shown nor read.</summary>
    public bool Shown { get; init; } = true;

    public const string OwnColor = "calendar";
    public static IReadOnlyList<(string Key, string Label, int Rgb)> Colors => [("teal", Tr("青緑"), 0x0D9488), ("blue", Tr("青"), 0x2563EB), ("purple", Tr("紫"), 0x9333EA),
        ("pink", Tr("ピンク"), 0xDB2777), ("orange", Tr("オレンジ"), 0xEA580C), ("green", Tr("緑"), 0x16A34A), ("yellow", Tr("黄色"), 0xCA8A04), ("red", Tr("赤"), 0xDC2626)];
    public static PersonalEventColor? Rgb(string key) => Colors.FirstOrDefault(item => item.Key == key) is { Key: not null } color
        ? new((color.Rgb >> 16) / 255.0, (color.Rgb >> 8 & 255) / 255.0, (color.Rgb & 255) / 255.0) : null;
    /// <summary>Where the calendar comes from, without anything that gives access to it.</summary>
    [JsonIgnore] public string Source => Address is not null && Uri.TryCreate(Address, UriKind.Absolute, out var address) ? address.IdnHost
        : Path.GetFileName((File ?? "").Replace('\\', '/'));
    [JsonIgnore] public bool Valid => Id != Guid.Empty && ValidName(Name) && (Color == OwnColor || Rgb(Color) is not null)
        && (Address is null) != (File is null) && (Address is null ? File!.Length is > 0 and <= 32_767 : CalendarAddress.TryReadStored(Address, out _, out _));
    public static bool ValidName(string? name) => name is { Length: > 0 and <= MaximumName } && name == name.Trim() && !name.Any(char.IsControl);
}

/// <summary>The user's choices for personal events. Everything starts off, and Home needs its own switch.</summary>
public sealed record PersonalCalendarSettings
{
    public const int CurrentVersion = 1;
    public const int MaximumCalendars = 10;
    public int Version { get; init; } = CurrentVersion;
    [JsonRequired] public bool Enabled { get; init; }
    public bool ShowsInTimetable { get; init; } = true;
    public bool ShowsOnHome { get; init; }
    public PersonalEventExactStyle ExactStyle { get; init; }
    [JsonRequired] public IReadOnlyList<PersonalCalendar> Calendars { get; init; } = [];
    [JsonIgnore] public bool Active => Enabled && Calendars.Any(calendar => calendar.Shown);
    [JsonIgnore] public bool Valid => Version == CurrentVersion && Enum.IsDefined(ExactStyle) && Calendars is { Count: <= MaximumCalendars }
        && Calendars.All(calendar => calendar is { Valid: true }) && Calendars.Select(calendar => calendar.Id).Distinct().Count() == Calendars.Count;
    /// <summary>The first color that no other calendar uses.</summary>
    public string NextColor() => (PersonalCalendar.Colors.FirstOrDefault(color => Calendars.All(calendar => calendar.Color != color.Key)) is { Key: { } key } ? key : PersonalCalendar.Colors[0].Key);
}

/// <summary>The shared address of a calendar.</summary>
public static class CalendarAddress
{
    public const int MaximumLength = 4096;
    private static readonly Regex Tokens = new("""[^\s<>"\u300c\u300d\u300e\u300f\uff08\uff09\u3001\u3002\uff0c\uff01\uff1f,]+""", RegexOptions.NonBacktracking);
    private static readonly Regex TokensWithMarks = new("""[^\s<>"\u300c\u300d\u300e\u300f\uff08\uff09\uff0c\uff01\uff1f]+""", RegexOptions.NonBacktracking);
    private static readonly Regex AsciiRun = new(@"[\x00-\x7f]+", RegexOptions.NonBacktracking);
    private static readonly Regex Scheme = new(@"[a-zA-Z][a-zA-Z0-9+.\-]*://", RegexOptions.NonBacktracking);

    // Registration still compares complete destinations, independently of display.
    private static string Canonical(string path, char separator) =>
        string.Join(separator.ToString(), path.Split(separator).Select(part => Uri.EscapeDataString(Uri.UnescapeDataString(part))));
    private static string Target(Uri uri)
    {
        // Decode within components only. An escaped slash or ampersand does not start a new path segment or parameter.
        var path = Canonical(uri.AbsolutePath, '/');
        if (uri.Query.Length == 0) return path;
        return path + "?" + string.Join("&", uri.Query[1..].Split('&').Select(part => Canonical(part, '=')));
    }

    private static bool SameHost(Uri left, Uri right) => left.Port == right.Port &&
        left.IdnHost.Equals(right.IdnHost, StringComparison.OrdinalIgnoreCase);

    public static bool SameDestination(string? left, string? right) =>
        TryReadStored(left, out var source, out _) && TryReadStored(right, out var other, out _) &&
        SameHost(source, other) && Target(source) == Target(other);

    public static string Hide(string text, string? address) => Filter(address)(text);

    // Prepare the registration once for all the names and locations in a file.
    internal static Func<string, string> Filter(string? address)
    {
        if (string.IsNullOrEmpty(address) || !TryReadStored(address, out var source, out _)) return static text => text;
        var registered = source.IdnHost.TrimEnd('.');
        static string Decode(string value)
        {
            for (var level = 0; level < 8 && value.Contains('%'); level++)
            {
                var next = Uri.UnescapeDataString(value);
                if (next == value) break;
                value = next;
            }
            return value.Replace("\\", "");
        }
        var tokens = Decode(source.PathAndQuery).IndexOfAny([',', '\u3001', '\u3002']) < 0 ? Tokens : TokensWithMarks;
        var keys = source.PathAndQuery.Split(['/', '?', '&', '=', '#'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Decode).Where(key => key.Length >= 16 && key.All(char.IsAscii)
                && (key.Length >= 24 || key.Contains('@') || key.Any(char.IsAsciiDigit))).ToArray();
        var site = new Regex(@"(?<![a-zA-Z0-9.\-])" + Regex.Escape(registered) + @"\.?(?::[0-9]*)?[/#?]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        string Shorten(Match match)
        {
            var original = match.Value;
            var link = original.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'');
            var decoded = link.Replace("\\", "");
            if (!decoded.Contains('%') && !decoded.Contains(registered, StringComparison.OrdinalIgnoreCase) && !decoded.Contains("://", StringComparison.Ordinal)) return original;
            for (var level = 0; level <= 8; level++)
            {
                string? outer = null;
                var prefix = "";
                foreach (var scheme in Scheme.EnumerateMatches(decoded))
                {
                    // Only parse the authority. A long path or Japanese text after it
                    // must not prevent recognition of the host.
                    var rest = decoded.AsSpan(scheme.Index + scheme.Length);
                    var end = rest.IndexOfAny("/?#&\\ \t\r\n".AsSpan());
                    var authority = end < 0 ? rest : rest[..end];
                    if (authority.Length > MaximumLength || !Uri.TryCreate("https://" + authority.ToString(), UriKind.Absolute, out var uri)) continue;
                    var host = uri.IdnHost.TrimEnd('.');
                    if (outer is null)
                    {
                        outer = host;
                        // An encoded outer URL can precede an already readable inner one.
                        // Never copy an undecoded URL back as a label.
                        if (!decoded.AsSpan(0, scheme.Index).Contains('%') && link.StartsWith(decoded[..scheme.Index], StringComparison.Ordinal))
                            prefix = decoded[..scheme.Index];
                    }
                    if (host.Equals(registered, StringComparison.OrdinalIgnoreCase))
                        return prefix + outer + original[link.Length..];
                }
                var bare = site.Match(decoded);
                if (bare.Success)
                {
                    if (outer is not null) return prefix + outer + original[link.Length..];
                    var before = decoded[..bare.Index];
                    return (link.StartsWith(before, StringComparison.Ordinal) ? before : "") + registered + original[link.Length..];
                }
                if (level == 8 || !decoded.Contains('%')) break;
                var next = Uri.UnescapeDataString(decoded);
                if (next == decoded) break;
                decoded = next;
            }
            return original;
        }

        return text => tokens.Replace(text, match =>
        {
            var result = Shorten(match);
            if (keys.Length == 0) return result;
            var link = result.Contains("://", StringComparison.Ordinal);
            return AsciiRun.Replace(result, part =>
            {
                var value = Decode(part.Value);
                return keys.Any(key => !(link && key.Contains('@')) && value.Contains(key, StringComparison.OrdinalIgnoreCase))
                    ? "" : part.Value;
            });
        });
    }

    /// <summary>Reads an address as services show it. A webcal address is the same address over HTTPS.</summary>
    public static bool TryRead(string? text, out Uri address, out string error) =>
        Read(text, false, out address, out error);

    // AbsoluteUri can expand each input byte to a three-character percent escape.
    internal static bool TryReadStored(string? text, out Uri address, out string error) =>
        Read(text, true, out address, out error);

    private static bool Read(string? text, bool stored, out Uri address, out string error)
    {
        address = null!; error = "";
        text = text?.Trim() ?? "";
        if (text.Length == 0) { error = Tr("カレンダーのURLを入力してください。"); return false; }
        foreach (var scheme in new[] { "webcal://", "webcals://" })
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) text = "https://" + text[scheme.Length..];
        var tooLong = stored ? text.Length > 3 * MaximumLength : System.Text.Encoding.UTF8.GetByteCount(text) > MaximumLength;
        if (tooLong || !Uri.TryCreate(text, UriKind.Absolute, out var value) || value.Host.Length == 0) { error = Tr("URLの形式を確認してください。"); return false; }
        if (value.Scheme != Uri.UriSchemeHttps) { error = Tr("「https://」で始まるURLを入力してください。"); return false; }
        if (value.UserInfo.Length > 0) { error = Tr("ユーザー名やパスワードを含むURLは使えません。"); return false; }
        address = value.Fragment.Length == 0 ? value : new UriBuilder(value) { Fragment = "" }.Uri;
        return true;
    }
}
