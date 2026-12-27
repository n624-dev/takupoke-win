using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Takupoke.Core;

public sealed record CountdownRange(DateOnly Start, DateOnly End)
{
    [JsonIgnore] public bool Valid => Start <= End;
}

/// <summary>A titled event on one or more separate date ranges, in order.</summary>
public sealed record CountdownDates(string Title, IReadOnlyList<CountdownRange> Ranges)
{
    public const int MaximumTitleBytes = 4096;
    public static CountdownDates Single(string title, DateOnly start, DateOnly? end = null) => new(title, [new(start, end ?? start)]);
    [JsonIgnore] public DateOnly Start => Ranges[0].Start;
    [JsonIgnore] public DateOnly End => Ranges[^1].End;
    [JsonIgnore] public bool Valid => ValidTitle(Title) && Ranges is { Count: > 0 } && Ranges.All(range => range is { Valid: true })
        && Ranges.Zip(Ranges.Skip(1)).All(pair => pair.First.End < pair.Second.Start);
    internal static bool ValidTitle(string? title) => !string.IsNullOrWhiteSpace(title) && Encoding.UTF8.GetByteCount(title) <= MaximumTitleBytes;

    public CountdownPhase Phase(DateOnly day) => day < Start ? new(CountdownStage.Upcoming, Start.DayNumber - day.DayNumber)
        : day > End ? new(CountdownStage.Finished)
        : Start == End ? new(CountdownStage.Today)
        : day == Start ? new(CountdownStage.FirstDay)
        : day == End ? new(CountdownStage.LastDay) : new(CountdownStage.InProgress);

    /// <summary>The elapsed part of origin…start. An origin that is not before the start is an error the user must fix.</summary>
    public CountdownProgress Progress(DateOnly? origin, DateOnly day)
    {
        if (origin is not { } from) return CountdownProgress.Hidden;
        var total = Start.DayNumber - from.DayNumber;
        if (total <= 0) return CountdownProgress.Invalid;
        return day < from ? CountdownProgress.Hidden : new(CountdownProgressState.Value, Math.Min(1, (double)(day.DayNumber - from.DayNumber) / total));
    }
    public bool Equals(CountdownDates? other) => other is not null && Title == other.Title && Ranges.SequenceEqual(other.Ranges);
    public override int GetHashCode() => HashCode.Combine(Title, Ranges.Count, Ranges.Count == 0 ? default : Start);
}

public enum CountdownStage { Upcoming, Today, FirstDay, InProgress, LastDay, Finished }
public readonly record struct CountdownPhase(CountdownStage Stage, int Days = 0)
{
    public bool Active => Stage is not (CountdownStage.Upcoming or CountdownStage.Finished);
    public string Label => Stage switch
    {
        CountdownStage.Upcoming => Trf($"まで あと{Days}日"), CountdownStage.Today => Tr("今日"), CountdownStage.FirstDay => Tr("今日から"),
        CountdownStage.InProgress => Tr("期間中"), CountdownStage.LastDay => Tr("最終日"), _ => Tr("終了")
    };
}
public enum CountdownProgressState { Hidden, Invalid, Value }
public readonly record struct CountdownProgress(CountdownProgressState State, double Fraction = 0)
{
    public static CountdownProgress Hidden => new(CountdownProgressState.Hidden);
    public static CountdownProgress Invalid => new(CountdownProgressState.Invalid);
}

/// <summary>From how many days before the start an item appears on the home page.</summary>
public enum CountdownLookahead { Always = 0, Week = 7, Fortnight = 14, Month = 30 }
public static class CountdownLookaheads
{
    public static IReadOnlyList<CountdownLookahead> All { get; } =
        [CountdownLookahead.Always, CountdownLookahead.Month, CountdownLookahead.Fortnight, CountdownLookahead.Week];
    public static bool Includes(this CountdownLookahead value, CountdownPhase phase) => phase.Stage switch
    {
        CountdownStage.Finished => false,
        CountdownStage.Upcoming => value == CountdownLookahead.Always || phase.Days <= (int)value,
        _ => true
    };
    public static string Label(this CountdownLookahead value) => value == CountdownLookahead.Always ? Tr("常時") : Trf($"{(int)value}日前");
}

public sealed record CountdownReminder(int DaysBefore, int Hour, int Minute)
{
    public const int MaximumDaysBefore = 365_000;
    public static IReadOnlyList<CountdownReminder> Defaults { get; } = [new(7, 20, 0), new(1, 20, 0)];
    [JsonIgnore] public bool Valid => DaysBefore is >= 0 and <= MaximumDaysBefore && Hour is >= 0 and < 24 && Minute is >= 0 and < 60;
    [JsonIgnore] public string Key => FormattableString.Invariant($"{DaysBefore}-{Hour}-{Minute}");
    [JsonIgnore] public string Label => Trf($"{(DaysBefore == 0 ? Tr("当日") : Trf($"{DaysBefore}日前"))} {Hour:00}:{Minute:00}（日本時間）");
    public DateTimeOffset? FireAt(DateOnly start) => Valid && start.DayNumber >= DaysBefore
        ? start.AddDays(-DaysBefore).AtJapanTime(Hour, Minute) : null;

    /// <summary>A complete number of days as typed, or null while the text is unfinished or out of range.</summary>
    public static int? ParseDays(string? text, CultureInfo? culture = null)
    {
        var trimmed = (text ?? "").Trim();
        culture ??= CultureInfo.CurrentCulture;
        var digits = trimmed.Select(c => CharUnicodeInfo.GetDecimalDigitValue(c)).ToArray();
        if (digits.Length is > 0 and <= 9 && digits.All(d => d >= 0))
        {
            var value = digits.Aggregate(0, (sum, digit) => sum * 10 + digit);
            return value <= MaximumDaysBefore ? value : null;
        }
        // Accept a thousands separator only where the culture itself would write it.
        return int.TryParse(trimmed, NumberStyles.AllowThousands, culture, out var grouped) && grouped is >= 0 and <= MaximumDaysBefore
            && trimmed == grouped.ToString("N0", culture) ? grouped : null;
    }
}

public sealed record CountdownPreferences
{
    public static string DefaultProgressLabel => Tr("設定期間の経過率");
    public bool ShowsOnHome { get; init; } = true;
    public CountdownLookahead Lookahead { get; init; } = CountdownLookahead.Always;
    public bool ShowsProgress { get; init; }
    /// <summary>The first day of the progress bar. The automatic exam display resolves its own origin instead.</summary>
    public DateOnly? ProgressStart { get; init; }
    public string? ProgressLabel { get; init; }
    public bool Notifications { get; init; }
    public IReadOnlyList<CountdownReminder> Reminders { get; init; } = CountdownReminder.Defaults;
    /// <summary>An empty label shows the bar alone.</summary>
    [JsonIgnore] public string DisplayedProgressLabel => (ProgressLabel ?? DefaultProgressLabel).Trim();
    [JsonIgnore] public bool Valid => Enum.IsDefined(Lookahead) && Reminders is { Count: > 0 } && Reminders.All(r => r is { Valid: true })
        && Reminders.Distinct().Count() == Reminders.Count
        && (ProgressLabel is null || Encoding.UTF8.GetByteCount(ProgressLabel) <= CountdownDates.MaximumTitleBytes);
    public bool Equals(CountdownPreferences? other) => other is not null && ShowsOnHome == other.ShowsOnHome && Lookahead == other.Lookahead
        && ShowsProgress == other.ShowsProgress && ProgressStart == other.ProgressStart && ProgressLabel == other.ProgressLabel
        && Notifications == other.Notifications && Reminders.SequenceEqual(other.Reminders);
    public override int GetHashCode() => HashCode.Combine(ShowsOnHome, Lookahead, ShowsProgress, ProgressStart, ProgressLabel, Notifications, Reminders.Count);
}

/// <summary>The stable ID of a published school event. Titles and dates may change under the same ID.</summary>
public sealed record CountdownEventReference(int Year, string EventId)
{
    [JsonIgnore] public bool Valid => Year is >= 1900 and <= 9998 && ValidEventId(EventId);
    [JsonIgnore] public string Key => FormattableString.Invariant($"{Year}:{EventId}");
    public static bool ValidEventId(string? id) => id is { Length: >= 1 and <= 128 } && char.IsAsciiLetterOrDigit(id[0])
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_');
}

/// <summary>A registered item: a school event when <see cref="Reference"/> is set, otherwise the user's own dates.</summary>
/// <param name="Dates">The user's dates, or the last known title and dates of the school event.</param>
/// <param name="Alias">The user's own name for a school event.</param>
public sealed record CountdownRegistration(Guid Id, CountdownDates Dates, CountdownPreferences Preferences,
    CountdownEventReference? Reference = null, string? Alias = null)
{
    [JsonIgnore] public string Title => Alias ?? Dates.Title;
    [JsonIgnore] public bool Valid => Preferences is { Valid: true } && Dates is { Valid: true } && (Reference is null
        ? Alias is null && Dates.Ranges.Count == 1
        : Reference.Valid && Dates.Ranges.All(r => r.Start.SchoolYear() == Reference.Year && r.End.SchoolYear() == Reference.Year)
            && (Alias is null || CountdownDates.ValidTitle(Alias)));
}

public enum CountdownExamMode { School, SelectedClass }
public sealed record CountdownAutomatic
{
    public static readonly Guid Identity = new("4a725859-effc-456a-9669-43ee2dbd2bf4");
    public bool Enabled { get; init; }
    public CountdownExamMode Mode { get; init; }
    public CountdownPreferences Preferences { get; init; } = new() { Lookahead = CountdownLookahead.Week };
    /// <summary>Progress origins the user set for single exam periods. Those of a class are private and stored elsewhere.</summary>
    public IReadOnlyList<CountdownCustomOrigin> CustomOrigins { get; init; } = [];
    public static string ModeLabel(CountdownExamMode mode) => mode == CountdownExamMode.School ? Tr("次の試験期間") : Tr("選択クラスの次の試験日");
    [JsonIgnore] public string Label => ModeLabel(Mode);
    [JsonIgnore] public bool Valid => Enum.IsDefined(Mode) && Preferences is { Valid: true } && CountdownCustomOrigin.AllValid(CustomOrigins, isPrivate: false);
}

public sealed record CountdownLibrary
{
    public const int CurrentVersion = 1;
    [JsonRequired] public int Version { get; init; } = CurrentVersion;
    [JsonRequired] public IReadOnlyList<CountdownRegistration> Registrations { get; init; } = [];
    // The encrypted origin is committed only when this random identifier is saved with the settings.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? OriginRevision { get; init; }
    [JsonRequired] public CountdownAutomatic Automatic { get; init; } = new();
    [JsonIgnore] public bool IsConfigured => Registrations.Count > 0 || Automatic.Enabled;
    [JsonIgnore] public bool Valid => Version == CurrentVersion && Automatic is { Valid: true } && Registrations is not null
        && Registrations.All(r => r is { Valid: true } && r.Id != CountdownAutomatic.Identity)
        && Registrations.Select(r => r.Id).Distinct().Count() == Registrations.Count
        && Registrations.Select(r => r.Reference).OfType<CountdownEventReference>().GroupBy(r => r).All(g => g.Count() == 1);
    public CountdownLibrary Saving(CountdownRegistration registration) => this with
    {
        Registrations = Registrations.Any(r => r.Id == registration.Id)
            ? Registrations.Select(r => r.Id == registration.Id ? registration : r).ToArray() : [.. Registrations, registration]
    };
    public CountdownLibrary Deleting(Guid id) => this with { Registrations = Registrations.Where(r => r.Id != id).ToArray() };
    /// <summary>Follows new titles and dates published under the same event IDs. Returns the same instance when nothing changed.</summary>
    public CountdownLibrary Following(CountdownEventIndex events)
    {
        var next = Registrations.Select(item => item.Reference is { } reference && events.ByReference.TryGetValue(reference, out var current)
            && !current.Dates.Equals(item.Dates) ? item with { Dates = current.Dates } : item).ToArray();
        return next.Zip(Registrations).All(pair => ReferenceEquals(pair.First, pair.Second)) ? this : this with { Registrations = next };
    }
}

public sealed record CountdownPublicEvent(CountdownEventReference Reference, CountdownDates Dates, string Tag);

/// <summary>Published events that carry an event ID, and the school years where every event does.</summary>
public sealed class CountdownEventIndex
{
    public static CountdownEventIndex Empty { get; } = new([], []);
    public IReadOnlyList<CountdownPublicEvent> Events { get; }
    public IReadOnlySet<int> CompleteYears { get; }
    public IReadOnlyDictionary<CountdownEventReference, CountdownPublicEvent> ByReference { get; }
    public CountdownEventIndex(IEnumerable<CountdownPublicEvent> events, IEnumerable<int> completeYears)
    {
        Events = events.Where(e => e.Dates.Valid).OrderBy(e => e.Dates.Start).ThenBy(e => e.Dates.End)
            .ThenBy(e => e.Reference.Key, StringComparer.Ordinal).ToArray();
        CompleteYears = completeYears.ToHashSet();
        ByReference = Events.ToDictionary(e => e.Reference);
    }
}
