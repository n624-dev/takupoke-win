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
    // Only compare complete addresses, never individual words or keys.
    private static readonly Regex SubscriptionStart = new(@"(?:https|webcals?)://",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Links = new("""[a-z][a-z0-9+.\-]*://[^\s<>"\u300c-\u300f\uff08\uff09\u3002\u3001\uff0c\uff01\uff1f]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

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

    public static string Hide(string text, string? address, bool savedName = false)
    {
        if (address is null || !text.Contains("://", StringComparison.Ordinal) || !TryRead(address, out var source, out _)) return text;
        var target = Target(source);
        var parameters = source.PathAndQuery.Count(c => c == '&');
        var shortened = savedName && text.Length == PersonalCalendar.MaximumName;
        bool Matches(string candidate, bool prefix = false)
        {
            // The length limit applies to registration, not to surrounding prose.
            if (candidate.Length > MaximumLength) candidate = candidate[..MaximumLength];
            if (!TryRead(candidate, out var uri, out _) || !SameHost(source, uri)) return false;
            var value = Target(uri);
            if (prefix) return target.StartsWith(value, StringComparison.Ordinal);
            if (!value.StartsWith(target, StringComparison.Ordinal)) return false;
            // A Japanese sentence can immediately follow the address. Match
            // the canonical UTF-8 spelling, then hide the entire token.
            return value.Length == target.Length || !char.IsAscii(Uri.UnescapeDataString(value[target.Length..])[0]);
        }
        bool ContainsSubscription(string link)
        {
            // Inspect each level separately. Escaped delimiters in an inner
            // address still belong to its components at that level.
            var body = link[(link.IndexOf("://", StringComparison.Ordinal) + 3)..];
            for (var level = 0; ; level++)
            {
                foreach (var start in SubscriptionStart.EnumerateMatches(body))
                {
                    var length = Math.Min(MaximumLength + 1, body.Length - start.Index);
                    var nested = body.AsSpan(start.Index, length);
                    var remaining = parameters;
                    for (var i = start.Length; i < length; i++)
                    {
                        if (nested[i] == '&' && remaining-- == 0 || char.IsWhiteSpace(nested[i]))
                        {
                            nested = nested[..i];
                            break;
                        }
                    }
                    var candidate = nested.ToString();
                    if (Matches(candidate) || Matches(candidate.TrimEnd(')', ']', '}', ',', ';', '.', '!', '?'))) return true;
                    if (shortened && candidate.EndsWith('…') && Matches(candidate[..^1], prefix: true)) return true;
                }
                if (level == 3 || !body.Contains('%')) return false;
                // An already visible scheme has been checked with its
                // original component boundaries. Do not reinterpret %2F
                // in that address as a path separator on the next pass.
                var decoded = Uri.UnescapeDataString(SubscriptionStart.Replace(body, " "));
                if (decoded == body) return false;
                body = decoded;
            }
        }

        return Links.Replace(text, match =>
        {
            var link = match.Value;
            var trimmed = link.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'', '…');
            foreach (var candidate in new[] { trimmed, link })
            {
                if (Matches(candidate)) return "…" + link[candidate.Length..];
                // Older automatic names could have been shortened before the address was hidden.
                if (shortened && link.EndsWith('…') && candidate == trimmed && Matches(candidate, prefix: true)) return "…";
            }
            if (!ContainsSubscription(link)) return link;
            return shortened && link.EndsWith('…') ? "…" : "…" + link[trimmed.Length..];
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
