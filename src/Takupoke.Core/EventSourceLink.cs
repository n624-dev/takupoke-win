namespace Takupoke.Core;

/// <summary>Where the original School Events PDF of a year is. The school's PDF keeps its address every year, so only the server knows
/// which year's PDF it holds now.</summary>
/// <param name="Address">The address the server sent, not yet judged.</param>
/// <param name="Ended">The server compares no PDF for this year, for example after the school replaced it.</param>
public readonly record struct EventSourceLink(string? Address, bool Ended)
{
    /// <summary>An answer saved before the server sent the address, or no answer at all.</summary>
    public static EventSourceLink Unspecified => default;
    public static EventSourceLink None => new(null, true);

    public Uri? For(int year) => Ended ? null : Address is { } address ? Official(address)
        : year == 2026 ? new("https://www.kagawa-nct.ac.jp/school_affairs/event/calender.pdf") : null;

    /// <summary>Only HTTPS pages on the school's own site are opened.</summary>
    private static Uri? Official(string value)
    {
        const string scheme = "https://";
        if (value.Length > 2048 || value.Any(c => c is < '!' or > '~' or '\\') || !value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var end = value.AsSpan(scheme.Length).IndexOfAny('/', '?', '#');
        var authority = end < 0 ? value.AsSpan(scheme.Length) : value.AsSpan(scheme.Length, end);
        return !authority.Contains('@') && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host == "www.kagawa-nct.ac.jp" && uri.Port == 443 ? uri : null;
    }
}
