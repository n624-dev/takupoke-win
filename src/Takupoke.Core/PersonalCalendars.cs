using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>A calendar that the user registered: a shared address or a file on this PC.</summary>
public sealed record PersonalCalendar(Guid Id, string Name)
{
    public const int MaximumName = 60;
    /// <summary>Anyone who knows the address can read the calendar, so it is only stored encrypted and never shown again.</summary>
    public string? Address { get; init; }
    public string? File { get; init; }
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
        && (Address is null) != (File is null) && (Address is null ? File!.Length is > 0 and <= 32_767 : CalendarAddress.TryRead(Address, out _, out _));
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
    // Keep commas inside a path or query, but split adjacent links.
    private static readonly Regex Tokens = new("""(?:[^\s<>"\u300c-\u300f\uff08\uff09\u3001\u3002\uff0c\uff01\uff1f,]|,(?!(?:[a-zA-Z]+:)?[a-zA-Z][a-zA-Z0-9+.\-]*(?:://|%3[aA]|%25)))+""");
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
        TryRead(left, out var source, out _) && TryRead(right, out var other, out _) &&
        SameHost(source, other) && Target(source) == Target(other);

    public static string Hide(string text, string? address)
    {
        if (address is null || (!text.Contains("://", StringComparison.Ordinal) && !text.Contains('%'))
            || !TryRead(address, out var source, out _)) return text;
        var registered = source.IdnHost.TrimEnd('.');
        return Tokens.Replace(text, match =>
        {
            var original = match.Value;
            var link = original.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'');
            var decoded = link;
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
                if (level == 8 || !decoded.Contains('%')) break;
                var next = Uri.UnescapeDataString(decoded);
                if (next == decoded) break;
                decoded = next;
            }
            return original;
        });
    }

    /// <summary>Reads an address as services show it. A webcal address is the same address over HTTPS.</summary>
    public static bool TryRead(string? text, out Uri address, out string error)
    {
        address = null!; error = "";
        text = text?.Trim() ?? "";
        if (text.Length == 0) { error = Tr("カレンダーのURLを入力してください。"); return false; }
        foreach (var scheme in new[] { "webcal://", "webcals://" })
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) text = "https://" + text[scheme.Length..];
        if (text.Length > MaximumLength || !Uri.TryCreate(text, UriKind.Absolute, out var value) || value.Host.Length == 0) { error = Tr("URLの形式を確認してください。"); return false; }
        if (value.Scheme != Uri.UriSchemeHttps) { error = Tr("「https://」で始まるURLを入力してください。"); return false; }
        if (value.UserInfo.Length > 0) { error = Tr("ユーザー名やパスワードを含むURLは使えません。"); return false; }
        address = value.Fragment.Length == 0 ? value : new UriBuilder(value) { Fragment = "" }.Uri;
        return true;
    }
}
