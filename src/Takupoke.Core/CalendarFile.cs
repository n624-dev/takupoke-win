using System.Globalization;
using System.Text;

namespace Takupoke.Core;

/// <summary>The file is not a calendar, is cut off, or is larger than the app reads.</summary>
public sealed class CalendarFileException(string message) : Exception(message);

/// <summary>What a calendar file holds for some days.</summary>
/// <param name="Complete">False when there were too many events to list all of them.</param>
public sealed record CalendarFileEvents(IReadOnlyList<PersonalEvent> Events, bool Complete);

/// <summary>An iCalendar file (RFC 5545), as calendar services publish it. Events that cannot be read are counted, not guessed.</summary>
public sealed class CalendarFile
{
    public const int MaximumBytes = 10 * 1024 * 1024;
    public const int MaximumEvents = 30_000;
    public const int MaximumListed = 3_000;
    // Bound the work before resolving versions, separately from the number of live events.
    private const int MaximumComponents = 4 * MaximumEvents;
    private const int MaximumText = 4_000;
    private static readonly TimeSpan MaximumTime = TimeSpan.FromSeconds(5);

    private sealed record Property(string Name, IReadOnlyDictionary<string, string> Parameters, string Value);
    private sealed class Component(string name)
    {
        public string Name { get; } = name;
        public bool Broken { get; set; }
        public List<Property> Properties { get; } = [];
        public List<Component> Children { get; } = [];
        public Property? First(string name) => Properties.FirstOrDefault(item => item.Name == name);
        public IEnumerable<Property> All(string name) => Properties.Where(item => item.Name == name);
    }
    private readonly record struct Moment(DateTime Local, bool IsDate, CalendarZone Zone)
    {
        public DateOnly Day => DateOnly.FromDateTime(Local);
        public DateTimeOffset Instant => Zone.At(Local);
        public DateTime DayIn(CalendarZone zone) => IsDate ? Local.Date : zone.Local(Instant).Date;
        public DateTime KeyFor(Moment parent)
        {
            if (parent.IsDate) return DayIn(parent.Zone);
            return IsDate ? parent.Zone.At(Local.Date + parent.Local.TimeOfDay).UtcDateTime : Instant.UtcDateTime;
        }
    }
    /// <summary>Either a fixed length, or days on the calendar followed by a length.</summary>
    private readonly record struct Length(int Days, TimeSpan Time)
    {
        public TimeSpan Longest => TimeSpan.FromDays(Days) + Time;
    }
    private sealed class Entry
    {
        public required string Uid { get; init; }
        public bool Anonymous { get; init; }
        public string OriginalTitle { get; init; } = "";
        public string? OriginalLocation { get; init; }
        public required string Title { get; init; }
        public string? Location { get; init; }
        public required Moment Start { get; init; }
        public required Length Length { get; init; }
        public bool Cancelled { get; init; }
        public long Sequence { get; init; }
        public Moment? Replaces { get; init; }
        public CalendarRecurrence? Rule { get; init; }
        public Func<DateTime, bool> Ended { get; init; } = _ => false;
        public SortedDictionary<DateTime, (Moment Start, Length Length)> Extra { get; } = [];
        public bool ThisAndFuture { get; init; }
        public DateTime? CancelledFrom { get; set; }
        private HashSet<DateTime>? _exceptions, _days;
        public void Exclude(Moment moment)
        {
            if (moment.IsDate && !Start.IsDate) (_days ??= []).Add(moment.Local.Date);
            else (_exceptions ??= []).Add(moment.KeyFor(Start));
        }
        public bool Excluded(Moment moment)
        {
            var key = moment.KeyFor(Start);
            return key >= CancelledFrom || _exceptions?.Contains(key) == true
                || _days is not null && _days.Contains(moment.DayIn(Start.Zone));
        }
    }

    private readonly List<Entry> _entries = [];
    public string? Name { get; private set; }
    public PersonalEventColor? Color { get; private set; }
    /// <summary>Events in the file that could not be read, or whose repetition could not.</summary>
    public int Unreadable { get; private set; }
    public int Count => _entries.Count;
    private CalendarFile() { }

    /// <exception cref="CalendarFileException">The content cannot be used as a calendar.</exception>
    public static CalendarFile Parse(byte[] bytes, CancellationToken token = default, string? address = null, Action<byte[]>? keep = null)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > MaximumBytes) throw new CalendarFileException("カレンダーのサイズが上限（10MB）を超えています。");
        var file = new CalendarFile();
        var filter = CalendarAddress.Filter(address);
        var retained = keep is null ? null : new StringBuilder();
        var calendars = Components(Text(bytes), token, retained, filter);
        file.Name = calendars.Select(calendar => (calendar.First("X-WR-CALNAME") ?? calendar.First("NAME"))?.Value).Select(value => Display(Line(value), PersonalCalendar.MaximumName, filter)).FirstOrDefault(value => value.Length > 0);
        file.Color = calendars.Select(calendar => calendar.First("X-APPLE-CALENDAR-COLOR")?.Value).Select(HexColor).FirstOrDefault(value => value is not null);
        var entries = new List<Entry>();
        foreach (var calendar in calendars) file.Read(calendar, entries, filter, token);
        file.Resolve(entries, token);
        if (retained is not null)
        {
            var content = Encoding.UTF8.GetBytes(retained.ToString());
            if (content.Length > MaximumBytes) throw new CalendarFileException("カレンダーのサイズが上限（10MB）を超えています。");
            keep!(content);
        }
        return file;
    }

    /// <summary>The events that touch the days, from the first to the one before the end.</summary>
    public CalendarFileEvents Events(string calendarId, string calendarTitle, PersonalEventColor? color, DateOnly first, DateOnly end, CancellationToken token = default)
    {
        var events = new List<PersonalEvent>(); var complete = true;
        var from = first.AtJapanTime(); var to = end.AtJapanTime();
        void Add(Entry entry, Moment start, Length length)
        {
            PersonalEventSpan span; string key;
            if (start.IsDate)
            {
                var last = start.Day.AddDays(Math.Max(1, length.Days) - 1);
                if (last < first || start.Day >= end) return;
                span = new PersonalEventSpan.AllDay(start.Day, last); key = start.Day.Iso();
            }
            else
            {
                var begins = start.Instant;
                var ends = (length.Days == 0 ? begins : start.Zone.At(start.Local.AddDays(length.Days))) + length.Time;
                if (ends < from || ends == from && begins < from || begins >= to) return;
                span = new PersonalEventSpan.Timed(begins, ends); key = begins.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            }
            if (events.Count >= MaximumListed) { complete = false; return; }
            events.Add(new(calendarId + "|" + entry.Uid + "|" + key, entry.Title, calendarTitle, entry.Location, span, color) { OriginalTitle = entry.OriginalTitle });
        }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var entry in _entries)
        {
            token.ThrowIfCancellationRequested();
            // A file made to take forever only loses its own events.
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > MaximumTime) { complete = false; break; }
            if (events.Count == MaximumListed && !complete) break;
            try
            {
                if (entry.Rule is null && entry.Extra.Count == 0)
                {
                    if (!entry.Excluded(entry.Start)) Add(entry, entry.Start, entry.Length);
                    continue;
                }
                // A day on each side covers every time zone.
                var earliest = Shift(from.UtcDateTime, -entry.Length.Longest - TimeSpan.FromDays(2)); var latest = Shift(to.UtcDateTime, TimeSpan.FromDays(2));
                bool Ended(DateTime local) => entry.Ended(local) || entry.CancelledFrom is { } cutoff
                    && (entry.Start with { Local = local }).KeyFor(entry.Start) >= cutoff;
                var starts = entry.Rule?.Starts(entry.Start.Local, earliest, latest, Ended) ?? [entry.Start.Local];
                var seen = new HashSet<DateTime>();
                foreach (var local in starts)
                {
                    token.ThrowIfCancellationRequested();
                    if (local < earliest || local > latest) continue;
                    var start = entry.Start with { Local = local };
                    var key = start.KeyFor(entry.Start);
                    if (!entry.Extra.ContainsKey(key) && seen.Add(key) && !entry.Excluded(start)) Add(entry, start, entry.Length);
                    if (events.Count == MaximumListed && !complete) break;
                }
                // A PERIOD can be longer than the parent. Add checks its own end against the window.
                foreach (var (start, length) in entry.Extra.Values)
                {
                    token.ThrowIfCancellationRequested();
                    if (seen.Add(start.KeyFor(entry.Start)) && !entry.Excluded(start)) Add(entry, start, length);
                    if (events.Count == MaximumListed && !complete) break;
                }
            }
            catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException) { complete = false; }
        }
        return new(events, complete);
    }
    private static DateTime Shift(DateTime value, TimeSpan by) =>
        new(Math.Clamp(value.Ticks + by.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks));

    private void Read(Component calendar, List<Entry> entries, Func<string, string> filter, CancellationToken token)
    {
        var described = calendar.Children.Where(child => child.Name == "VTIMEZONE").Select(child => (Id: child.First("TZID")?.Value.Trim() ?? "", Zone: child))
            .GroupBy(item => item.Id).ToDictionary(group => group.Key, group => group.Last().Zone);
        var zones = new Dictionary<string, CalendarZone?>();
        CalendarZone Zone(string id)
        {
            if (!zones.TryGetValue(id, out var zone))
            {
                zone = CalendarZone.Known(id);
                if (zone is null && described.TryGetValue(id, out var component))
                    try { zone = Described(component); } catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException) { }
                zones[id] = zone;
            }
            return zone ?? throw new FormatException("Unknown time zone.");
        }
        var cancel = calendar.First("METHOD")?.Value.Trim().Equals("CANCEL", StringComparison.OrdinalIgnoreCase) == true;
        var dateZone = calendar.First("X-WR-TIMEZONE")?.Value.Trim();
        foreach (var component in calendar.Children.Where(child => child.Name == "VEVENT"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var entry = Event(component, Zone, dateZone, "#" + (entries.Count + 1), cancel, filter);
                if (entry.ThisAndFuture && !entry.Cancelled) Unreadable++;
                entries.Add(entry);
            }
            catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException or OverflowException) { Unreadable++; }
        }
    }

    // UIDs have file-wide scope. Resolve the parent before interpreting any recurrence identifiers.
    private void Resolve(List<Entry> entries, CancellationToken token)
    {
        foreach (var series in entries.GroupBy(entry => (entry.Anonymous, entry.Uid)))
        {
            token.ThrowIfCancellationRequested();
            var master = series.Where(entry => entry.Replaces is null && !entry.Cancelled).MaxBy(entry => entry.Sequence);
            var cancelled = series.Where(entry => entry.Replaces is null && entry.Cancelled).Max(entry => (long?)entry.Sequence);
            var active = master is not null && (cancelled is null || master.Sequence > cancelled) ? master : null;
            var changes = new List<(DateTime Key, Entry Entry)>();
            foreach (var entry in series)
            {
                if (entry.Replaces is not { } target) continue;
                try { changes.Add((target.KeyFor(master?.Start ?? target), entry)); }
                catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException) { Unreadable++; }
            }
            foreach (var group in changes.GroupBy(change => change.Key).OrderBy(group => group.Key))
            {
                // A newer move can restore one occurrence without restoring the rest of a cancelled range.
                foreach (var (_, range) in group.Where(item => item.Entry.ThisAndFuture))
                {
                    if (active is not null) active.CancelledFrom ??= group.Key;
                    cancelled = Math.Max(cancelled ?? 0, range.Sequence);
                }
                var change = group.Select(item => item.Entry).MaxBy(entry => (entry.Sequence, entry.Cancelled))!;
                active?.Exclude(change.Replaces!.Value);
                if (!change.Cancelled && !change.ThisAndFuture && (cancelled is null || change.Sequence > cancelled)) _entries.Add(change);
            }
            if (active is not null && (active.CancelledFrom is not { } cutoff || active.Start.KeyFor(active.Start) < cutoff
                || active.Extra.Keys.Any(key => key < cutoff))) _entries.Add(active);
            if (_entries.Count > MaximumEvents) throw new CalendarFileException("カレンダーの予定が多すぎます（上限は3万件）。");
        }
        // Apply the display budget in a stable order even for files split into several calendars.
        _entries.Sort((left, right) =>
        {
            var order = (left.Replaces is not null).CompareTo(right.Replaces is not null);
            if (order == 0) order = left.Anonymous.CompareTo(right.Anonymous);
            if (order == 0 && left.Anonymous) order = left.Start.Local.CompareTo(right.Start.Local);
            if (order == 0 && left.Anonymous) order = string.CompareOrdinal(left.OriginalTitle, right.OriginalTitle);
            if (order == 0 && left.Anonymous) order = string.CompareOrdinal(left.OriginalLocation, right.OriginalLocation);
            if (order == 0) order = string.CompareOrdinal(left.Uid, right.Uid);
            if (order == 0) order = Nullable.Compare(left.Replaces?.Local, right.Replaces?.Local);
            return order;
        });
    }

    private static Entry Event(Component component, Func<string, CalendarZone> zone, string? dateZone, string fallback, bool cancel, Func<string, string> filter)
    {
        if (component.Broken || component.All("RECURRENCE-ID").Skip(1).Any()) throw new FormatException("Broken event.");
        var uid = component.First("UID")?.Value.Trim();
        var sequence = long.TryParse(component.First("SEQUENCE")?.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var identifier = component.First("RECURRENCE-ID");
        var replaces = identifier is null ? (Moment?)null : Time(identifier, zone);
        var range = identifier?.Parameters.GetValueOrDefault("RANGE");
        cancel |= component.First("STATUS")?.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase) == true;
        if (range is not null && !range.Equals("THISANDFUTURE", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Unsupported recurrence range.");
        if (cancel || range is not null)
        {
            if (string.IsNullOrEmpty(uid)) throw new FormatException("Cancellation without a UID.");
            // An unsupported range edit makes the original occurrences just as uncertain as the replacements.
            return new Entry { Uid = uid, Sequence = sequence, Cancelled = cancel, Replaces = replaces, ThisAndFuture = range is not null,
                Start = default, Length = default, Title = "" };
        }
        var startProperty = component.First("DTSTART") ?? throw new FormatException("Event without a start.");
        var start = Time(startProperty, zone);
        Length length;
        if (component.First("DTEND") is { } endProperty)
        {
            var end = Time(endProperty, zone);
            if (end.IsDate != start.IsDate) throw new FormatException("Mixed dates and times.");
            // Outlook can mark a whole day given as midnight to midnight.
            if (!start.IsDate && component.First("X-MICROSOFT-CDO-ALLDAYEVENT")?.Value.Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase) == true
                && start.Local.TimeOfDay == TimeSpan.Zero && end.Local.TimeOfDay == TimeSpan.Zero && end.Local > start.Local)
            { start = start with { IsDate = true }; end = end with { IsDate = true }; }
            length = start.IsDate ? new(end.Day.DayNumber - start.Day.DayNumber, TimeSpan.Zero) : new(0, end.Instant - start.Instant);
        }
        else if (component.First("DURATION") is { } duration) length = Duration(duration.Value);
        else length = new(start.IsDate ? 1 : 0, TimeSpan.Zero);
        if (length.Days < 0 || length.Time < TimeSpan.Zero || start.IsDate && length.Time != TimeSpan.Zero) throw new FormatException("Broken length.");
        if (!start.IsDate) _ = start.Instant;
        else if (!string.IsNullOrEmpty(dateZone) && !startProperty.Parameters.ContainsKey("TZID") && !startProperty.Value.TrimEnd().EndsWith('Z'))
            start = start with { Zone = zone(dateZone) };

        CalendarRecurrence? rule = null; Func<DateTime, bool> ended = _ => false;
        var rules = component.All("RRULE").ToArray();
        if (component.First("EXRULE") is not null || rules.Length > 1 || replaces is not null &&
            (rules.Length > 0 || component.First("RDATE") is not null || component.First("EXDATE") is not null))
            throw new FormatException("Unsupported recurrence.");
        if (rules.Length == 1)
        {
            rule = CalendarRecurrence.Parse(rules[0].Value, start.Local);
            if (rule.Until is { } until) ended = End(until, start);
        }
        var location = Line(component.First("LOCATION")?.Value);
        var title = Line(component.First("SUMMARY")?.Value);
        if (title.Length == 0) title = Tr("（タイトルなし）");
        var entry = new Entry
        {
            Uid = string.IsNullOrEmpty(uid) ? fallback : uid, Anonymous = string.IsNullOrEmpty(uid),
            OriginalTitle = PersonalEventDay.Normalized(title), OriginalLocation = PersonalEventDay.Normalized(location),
            Title = Display(title, MaximumText, filter) is { Length: > 0 } shown ? shown : Tr("（タイトルなし）"),
            Location = Display(location, MaximumText, filter) is { Length: > 0 } place ? place : null,
            Start = start, Length = length, Replaces = replaces, Rule = rule, Ended = ended,
            Sequence = sequence
        };
        if (replaces is null)
        {
            foreach (var property in component.All("EXDATE")) foreach (var value in property.Value.Split(',')) entry.Exclude(Time(property with { Value = value }, zone));
            foreach (var property in component.All("RDATE")) foreach (var value in property.Value.Split(','))
            {
                var parts = value.Split('/');
                var begins = Time(property with { Value = parts[0] }, zone);
                if (start.IsDate && !begins.IsDate)
                {
                    var local = start.Zone.Local(begins.Instant);
                    if (local.TimeOfDay != TimeSpan.Zero) throw new FormatException("Extra date is not at midnight.");
                    begins = new(local.Date, true, start.Zone);
                }
                if (begins.IsDate != start.IsDate || parts.Length > 2) throw new FormatException("Broken extra date.");
                var extra = length;
                if (parts.Length == 2)
                {
                    if (begins.IsDate) throw new FormatException("Period without a time.");
                    if (parts[1].TrimStart('+').StartsWith('P')) extra = Duration(parts[1]);
                    else
                    {
                        var end = Time(property with { Value = parts[1] }, zone);
                        if (end.IsDate) throw new FormatException("Period without an end time.");
                        extra = new(0, end.Instant - begins.Instant);
                    }
                    if (extra.Longest <= TimeSpan.Zero) throw new FormatException("Broken period.");
                }
                var key = begins.KeyFor(start);
                if (parts.Length == 2) entry.Extra[key] = (begins, extra);
                else entry.Extra.TryAdd(key, (begins, extra));
            }
        }
        return entry;
    }
    private static Func<DateTime, bool> End(string value, Moment start)
    {
        var until = Time(value.Trim(), CalendarZone.Utc, start.Zone);
        // An end given as a day includes that whole day.
        if (until.IsDate || start.IsDate)
        {
            var day = until.DayIn(start.Zone);
            return local => local.Date > day;
        }
        var limit = until.Instant;
        return local => start.Zone.At(local) > limit;
    }

    private static CalendarZone Described(Component zone)
    {
        var changes = new List<CalendarZone.Change>();
        foreach (var part in zone.Children.Where(child => child.Name is "STANDARD" or "DAYLIGHT"))
        {
            var start = Time((part.First("DTSTART")?.Value ?? "").Trim(), CalendarZone.Utc, CalendarZone.Utc).Local;
            var from = Offset(part.First("TZOFFSETFROM")?.Value); var to = Offset(part.First("TZOFFSETTO")?.Value);
            var latest = new DateTime(2200, 1, 1);
            IEnumerable<DateTime> starts = [start];
            if (part.First("RRULE") is { } text)
            {
                var rule = CalendarRecurrence.Parse(text.Value, start); Func<DateTime, bool> ended = _ => false;
                if (rule.Until is { } value)
                {
                    var until = Time(value.Trim(), CalendarZone.Utc, CalendarZone.Utc);
                    // The end is in UTC, and the clock still shows the offset before the change.
                    var limit = until.IsDate ? until.Local.AddDays(1) : value.TrimEnd().EndsWith('Z') ? until.Local + from : until.Local;
                    ended = local => local > limit;
                }
                starts = rule.Starts(start, start, latest, ended);
            }
            foreach (var property in part.All("RDATE")) starts = starts.Concat(property.Value.Split(',').Select(value => Time(value.Split('/')[0].Trim(), CalendarZone.Utc, CalendarZone.Utc).Local));
            changes.AddRange(starts.Select(local => new CalendarZone.Change(local, from, to)));
        }
        return CalendarZone.Described(changes);
    }
    private static TimeSpan Offset(string? value)
    {
        value = value?.Trim() ?? "";
        if (value.Length is not (5 or 7) || value[0] is not ('+' or '-') || !value.Skip(1).All(char.IsAsciiDigit)) throw new FormatException("Broken offset.");
        var offset = new TimeSpan(int.Parse(value.AsSpan(1, 2), CultureInfo.InvariantCulture), int.Parse(value.AsSpan(3, 2), CultureInfo.InvariantCulture),
            value.Length == 7 ? int.Parse(value.AsSpan(5, 2), CultureInfo.InvariantCulture) : 0);
        return offset > TimeSpan.FromHours(24) ? throw new FormatException("Broken offset.") : value[0] == '-' ? -offset : offset;
    }

    private static Moment Time(Property property, Func<string, CalendarZone> zone)
    {
        var value = property.Value.Trim();
        return Time(value, CalendarZone.Utc, !value.EndsWith('Z') && property.Parameters.TryGetValue("TZID", out var id) ? zone(id.Trim()) : CalendarZone.Japan);
    }
    private static Moment Time(string value, CalendarZone utc, CalendarZone local)
    {
        if (DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return new(day, true, local);
        var ends = value.EndsWith('Z'); var text = ends ? value[..^1] : value;
        // A leap second belongs to the minute before it.
        if (text.Length == 15 && text.EndsWith("60", StringComparison.Ordinal)) text = text[..13] + "59";
        return DateTime.TryParseExact(text, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? new(time, false, ends ? utc : local) : throw new FormatException("Broken time.");
    }
    private static Length Duration(string value)
    {
        var text = value.Trim(); var sign = text.StartsWith('-') ? -1 : 1; text = text.TrimStart('+', '-');
        if (!text.StartsWith('P') || text.Length < 3) throw new FormatException("Broken duration.");
        var days = 0; var time = TimeSpan.Zero; var clock = false; var number = "";
        foreach (var letter in text[1..])
        {
            if (char.IsAsciiDigit(letter)) { number += letter; if (number.Length > 8) throw new FormatException("Broken duration."); continue; }
            if (letter == 'T' && !clock && number.Length == 0) { clock = true; continue; }
            if (number.Length == 0) throw new FormatException("Broken duration.");
            var amount = int.Parse(number, CultureInfo.InvariantCulture); number = "";
            switch (letter)
            {
                case 'W' when !clock: days += amount * 7; break;
                case 'D' when !clock: days += amount; break;
                case 'H' when clock: time += TimeSpan.FromHours(amount); break;
                case 'M' when clock: time += TimeSpan.FromMinutes(amount); break;
                case 'S' when clock: time += TimeSpan.FromSeconds(amount); break;
                default: throw new FormatException("Broken duration.");
            }
        }
        if (number.Length > 0 || days is < 0 or > 100_000 || time > TimeSpan.FromDays(100_000)) throw new FormatException("Broken duration.");
        return new(days * sign, time * sign);
    }

    private static string Text(byte[] bytes)
    {
        // A long line can be folded inside one character, so lines are joined before the text is decoded.
        var joined = new byte[bytes.Length]; var length = 0;
        for (var index = 0; index < bytes.Length; index++)
        {
            var next = bytes[index] == '\r' && index + 1 < bytes.Length && bytes[index + 1] == '\n' ? index + 2 : bytes[index] is (byte)'\n' or (byte)'\r' ? index + 1 : -1;
            if (next < 0) { joined[length++] = bytes[index]; continue; }
            if (next < bytes.Length && bytes[next] is (byte)' ' or (byte)'\t') { index = next; continue; }
            joined[length++] = (byte)'\n'; index = next - 1;
        }
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(joined, 0, length).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { throw new CalendarFileException("カレンダーの文字コードを確認できません。UTF-8の.ics形式で書き出してください。"); }
    }
    private static bool Used(string component, string name) => component switch
    {
        "VCALENDAR" => name is "METHOD" or "NAME" or "X-WR-CALNAME" or "X-WR-TIMEZONE" or "X-APPLE-CALENDAR-COLOR",
        "VEVENT" => name is "DTSTART" or "DTEND" or "DURATION" or "UID" or "SUMMARY" or "LOCATION" or "STATUS" or "SEQUENCE"
            or "RRULE" or "EXRULE" or "RDATE" or "EXDATE" or "RECURRENCE-ID" or "X-MICROSOFT-CDO-ALLDAYEVENT",
        "VTIMEZONE" => name == "TZID",
        "STANDARD" or "DAYLIGHT" => name is "DTSTART" or "TZOFFSETFROM" or "TZOFFSETTO" or "RRULE" or "RDATE",
        _ => false
    };

    private static string SavedLine(Property property, string line, Func<string, string> filter)
    {
        if (property.Name is not ("SUMMARY" or "LOCATION" or "UID" or "NAME" or "X-WR-CALNAME")) return line;
        // Text parameters can themselves contain an address. None are used for these fields.
        if (property.Name == "UID") return "UID:" + property.Value;
        var text = Line(property.Value);
        var safe = filter(text);
        return property.Name + ":" + (safe == text ? property.Value : safe.Replace("\\", "\\\\"));
    }

    private static List<Component> Components(string text, CancellationToken token, StringBuilder? retained, Func<string, string> filter)
    {
        static CalendarFileException Broken() => new("カレンダー（.ics形式）として読み取れません。");
        var calendars = new List<Component>(); var open = new Stack<Component>(); var lines = 0; var components = 0;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            if (++lines > 6 * MaximumComponents) throw Broken();
            if (lines % 4096 == 0) token.ThrowIfCancellationRequested();
            var line = text[range];
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (Parse(line) is not { } property)
            {
                if (open.Count == 0 || open.Peek().Name != "VEVENT") throw Broken();
                open.Peek().Broken = true;
                // Preserve the unreadable event on reload without keeping its malformed text.
                retained?.Append("\n!");
                continue;
            }
            if (property.Name == "BEGIN")
            {
                var component = new Component(property.Value.Trim().ToUpperInvariant());
                if (++components > MaximumComponents) throw Broken();
                if (open.Count == 0 ? component.Name != "VCALENDAR" : open.Count >= 8 || component.Name == "VCALENDAR"
                    || component.Name == "VEVENT" && open.Count != 1) throw Broken();
                if (open.Count == 0) calendars.Add(component); else open.Peek().Children.Add(component);
                open.Push(component);
            }
            else if (open.Count == 0) throw Broken();
            else if (property.Name == "END") { if (open.Pop().Name != property.Value.Trim().ToUpperInvariant()) throw Broken(); }
            else
            {
                if (!Used(open.Peek().Name, property.Name)) continue;
                if (property.Name == "UID")
                {
                    // Use the same opaque ID before and after reload, including for cancellations.
                    var id = Line(property.Value);
                    if (filter(id) != id)
                    {
                        var bytes = Encoding.UTF8.GetBytes(property.Value.Trim());
                        property = property with { Value = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) };
                    }
                }
                open.Peek().Properties.Add(property);
                if (retained is not null) line = SavedLine(property, line, filter);
            }
            if (retained is not null)
            {
                if (retained.Length != 0) retained.Append('\n');
                retained.Append(line);
            }
        }
        if (calendars.Count == 0) throw Broken();
        if (open.Count > 0) throw new CalendarFileException("カレンダーが途中で切れています。");
        return calendars;
    }
    private static Property? Parse(string line)
    {
        var index = 0;
        while (index < line.Length && line[index] is not (':' or ';')) index++;
        if (index == 0 || index >= line.Length) return null;
        var name = line[..index].Trim().ToUpperInvariant();
        Dictionary<string, string>? parameters = null;
        while (index < line.Length && line[index] == ';')
        {
            var equals = line.IndexOf('=', index);
            if (equals < 0) return null;
            var key = line[(index + 1)..equals].Trim().ToUpperInvariant(); var value = new StringBuilder(); var quoted = false;
            for (index = equals + 1; index < line.Length && (quoted || line[index] is not (';' or ':')); index++)
                if (line[index] == '"') quoted = !quoted; else value.Append(line[index]);
            (parameters ??= []).TryAdd(key, value.ToString());
        }
        return index >= line.Length ? null : new(name, parameters ?? (IReadOnlyDictionary<string, string>)System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty, line[(index + 1)..]);
    }
    /// <summary>One line of display text without escapes or control characters.</summary>
    private static string Line(string? value)
    {
        if (value is null) return "";
        var text = new StringBuilder();
        for (var index = 0; index < value.Length; index++)
        {
            var letter = value[index];
            if (letter == '\\' && index + 1 < value.Length) letter = value[++index] is 'n' or 'N' ? ' ' : value[index];
            // Direction marks could reorder the text around the title.
            if (char.IsControl(letter)) letter = ' ';
            else if (letter is '\u200E' or '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') continue;
            if (letter != ' ' || text.Length > 0 && text[^1] != ' ') text.Append(letter);
        }
        return text.ToString().Trim();
    }
    private static string Display(string value, int maximum, Func<string, string> filter)
    {
        var result = filter(value).Trim();
        if (result.Length <= maximum) return result;
        var elements = StringInfo.GetTextElementEnumerator(result);
        for (var count = 0; count < maximum; count++)
            if (!elements.MoveNext()) return result;
        var last = elements.ElementIndex;
        return elements.MoveNext() ? result[..last] + "…" : result;
    }
    private static PersonalEventColor? HexColor(string? value)
    {
        value = value?.Trim() ?? "";
        return value.Length is 7 or 9 && value[0] == '#' && uint.TryParse(value.AsSpan(1, 6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? new((rgb >> 16) / 255.0, (rgb >> 8 & 255) / 255.0, (rgb & 255) / 255.0) : null;
    }
}
