namespace Takupoke.Core;

/// <summary>Turns the local times of a calendar file into instants.</summary>
public abstract class CalendarZone
{
    public static CalendarZone Utc { get; } = new Fixed(TimeSpan.Zero);
    /// <summary>Times without a zone are read as Japan's, like the rest of the app.</summary>
    public static CalendarZone Japan { get; } = new Fixed(TimeSpan.FromHours(9));

    protected abstract TimeSpan Offset(DateTime local);
    protected abstract TimeSpan OffsetAt(DateTime utc);
    internal DateTime Local(DateTimeOffset instant) => instant.UtcDateTime + OffsetAt(instant.UtcDateTime);
    public DateTimeOffset At(DateTime local)
    {
        var offset = Offset(local); var ticks = local.Ticks - offset.Ticks;
        return ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks ? throw new FormatException("Time is out of range.")
            : new(new DateTime(ticks, DateTimeKind.Utc));
    }

    /// <summary>A zone that Windows knows by its IANA or Windows name.</summary>
    public static CalendarZone? Known(string id)
    {
        if (id is "Asia/Tokyo" or "Japan" or "Tokyo Standard Time" or "JST") return Japan;
        if (id is "UTC" or "GMT" or "Etc/UTC" or "Etc/GMT") return Utc;
        try { return new Installed(TimeZoneInfo.FindSystemTimeZoneById(id)); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException or ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed class Fixed(TimeSpan offset) : CalendarZone
    {
        protected override TimeSpan Offset(DateTime local) => offset;
        protected override TimeSpan OffsetAt(DateTime utc) => offset;
    }
    private sealed class Installed(TimeZoneInfo zone) : CalendarZone
    {
        protected override TimeSpan OffsetAt(DateTime utc) => zone.GetUtcOffset(utc);
        protected override TimeSpan Offset(DateTime local)
        {
            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            // The first of two equal clock times, and the offset before a gap, as RFC 5545 defines.
            if (zone.IsAmbiguousTime(local)) return zone.GetAmbiguousTimeOffsets(local).Max();
            return zone.GetUtcOffset(zone.IsInvalidTime(local) ? local.AddHours(-3) : local);
        }
    }

    /// <summary>One change of the clock in a zone that the file describes itself.</summary>
    public readonly record struct Change(DateTime Local, TimeSpan From, TimeSpan To);
    public static CalendarZone Described(IEnumerable<Change> changes)
    {
        var ordered = changes.OrderBy(change => change.Local).ToArray();
        return ordered.Length == 0 ? throw new FormatException("Empty time zone.") : new Listed(ordered);
    }
    private sealed class Listed(Change[] changes) : CalendarZone
    {
        protected override TimeSpan OffsetAt(DateTime utc)
        {
            var low = 0; var high = changes.Length;
            while (low < high)
            {
                var middle = (low + high) / 2; var change = changes[middle];
                if (change.Local.Ticks - change.From.Ticks <= utc.Ticks) low = middle + 1; else high = middle;
            }
            return low == 0 ? changes[0].From : changes[low - 1].To;
        }
        protected override TimeSpan Offset(DateTime local)
        {
            var low = 0; var high = changes.Length;
            while (low < high) { var middle = (low + high) / 2; if (changes[middle].Local <= local) low = middle + 1; else high = middle; }
            if (low == 0) return changes[0].From;
            var change = changes[low - 1];
            return local - change.Local < change.To - change.From ? change.From : change.To;
        }
    }
}
