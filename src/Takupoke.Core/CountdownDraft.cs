using System.Globalization;

namespace Takupoke.Core;

/// <summary>The unsaved state of an editor. Text that is not a valid number stays as typed and blocks saving.</summary>
public sealed class CountdownDraft
{
    public sealed class Reminder(CountdownReminder value)
    {
        public CountdownReminder Value { get; private set; } = value;
        public string Text { get; private set; } = value.DaysBefore.ToString(CultureInfo.InvariantCulture);
        public bool Invalid { get; private set; }
        public void Enter(string text)
        {
            Text = text;
            var days = CountdownReminder.ParseDays(text, CultureInfo.GetCultureInfo("ja-JP"));
            Invalid = days is null;
            if (days is { } value) Value = Value with { DaysBefore = value };
        }
        public void SetTime(int hour, int minute) => Value = Value with { Hour = hour, Minute = minute };
    }

    public Guid Id { get; }
    public bool IsAutomatic { get; }
    public CountdownEventReference? Reference { get; }
    public CountdownDates? Published { get; }
    public string Title { get; set; } = "";
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public bool HasEnd { get; set; }
    public bool Enabled { get; set; }
    public CountdownExamMode Mode { get; set; }
    public CountdownPreferences Preferences { get; set; }
    public List<Reminder> Reminders { get; }

    private CountdownDraft(Guid id, CountdownPreferences preferences)
    { Id = id; Preferences = preferences; Reminders = preferences.Reminders.Select(r => new Reminder(r)).ToList(); }
    public CountdownDraft(DateOnly today) : this(Guid.NewGuid(), new CountdownPreferences()) => Start = End = today;
    public CountdownDraft(CountdownRegistration saved) : this(saved.Id, saved.Preferences)
    {
        Reference = saved.Reference; Published = saved.Reference is null ? null : saved.Dates;
        Title = saved.Reference is null ? saved.Dates.Title : saved.Alias ?? "";
        Start = saved.Dates.Start; End = saved.Dates.End; HasEnd = Start != End;
    }
    /// <summary>A school event, keeping the settings and the user's own name of the item it replaces.</summary>
    public CountdownDraft(CountdownPublicEvent item, CountdownRegistration? replacing) : this(new CountdownRegistration(
        replacing?.Id ?? Guid.NewGuid(), item.Dates, replacing?.Preferences ?? new(), item.Reference,
        replacing?.Reference is null ? null : replacing.Alias)) { }
    public CountdownDraft(CountdownAutomatic saved) : this(CountdownAutomatic.Identity, saved.Preferences)
    { IsAutomatic = true; Enabled = saved.Enabled; Mode = saved.Mode; }

    public DateOnly Goal => Published?.Start ?? Start;
    public bool EndsBeforeStart => Published is null && HasEnd && End < Start;
    public bool OriginNotBeforeGoal => Preferences.ShowsProgress && Preferences.ProgressStart >= Goal;
    public bool RemindersInvalid => Preferences.Notifications && (Reminders.Any(r => r.Invalid) || !Current.Valid);
    private CountdownPreferences Current => Preferences with { Reminders = Reminders.Select(r => r.Value).ToArray() };

    public void ShowProgress(bool enabled, DateOnly today) => Preferences = Preferences with
    { ShowsProgress = enabled, ProgressStart = enabled && !IsAutomatic ? Preferences.ProgressStart ?? today : Preferences.ProgressStart };
    /// <summary>Adds a condition on the nearest day that has none.</summary>
    public void AddReminder()
    {
        var used = Reminders.Select(r => r.Value.DaysBefore).ToHashSet();
        var days = 0; while (used.Contains(days)) days++;
        if (days <= CountdownReminder.MaximumDaysBefore) Reminders.Add(new(new(days, 20, 0)));
    }

    public CountdownRegistration Registration()
    {
        var name = Title.Trim();
        return Published is { } published ? new(Id, published, Current, Reference, name.Length == 0 ? null : name)
            : new(Id, CountdownDates.Single(name, Start, HasEnd ? End : Start), Current);
    }
    public CountdownAutomatic Automatic() => new() { Enabled = Enabled, Mode = Mode, Preferences = Current };
    public bool CanSave => IsAutomatic ? Current.Valid && !(Enabled && RemindersInvalid) : Registration().Valid && !RemindersInvalid;
}
