using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Win.ViewModels;

public enum PersonalCalendarStorage { Unloaded, Ready, Unavailable }

/// <summary>What is known about the content of one calendar.</summary>
/// <param name="UpdatedAt">When the shown content was read; null when there is none.</param>
/// <param name="Failure">Why the last attempt did not work.</param>
public sealed record PersonalCalendarStatus(DateTimeOffset? UpdatedAt = null, string? Failure = null, int Events = 0, int Unreadable = 0, bool Updating = false);

/// <summary>Events of the user's own calendars. They are only read, only shown, and never used to judge lessons or to notify.</summary>
public sealed partial class AppViewModel
{
    private static readonly TimeSpan PersonalInterval = TimeSpan.FromMinutes(15);
    private readonly PersonalCalendarStore _personalStore;
    private readonly CalendarFeedClient _calendarFeeds;
    private readonly SemaphoreSlim _personalEdits = new(1, 1);
    private readonly Dictionary<Guid, CalendarFile> _personalFiles = [];
    private readonly Dictionary<Guid, PersonalCalendarStatus> _personalStatuses = [];
    private readonly Dictionary<Guid, DateTimeOffset> _personalAttempts = [];
    private readonly Dictionary<DateOnly, (IReadOnlyList<PersonalEventItem>[] Days, bool Complete)> _personalWeeks = [];
    private CancellationTokenSource _personalSession = new();
    private readonly Dictionary<Guid, long> _personalRequests = [];
    private long _nextPersonalRequest;
    private Task _personalRefresh = Task.CompletedTask;

    public PersonalCalendarStorage PersonalStorage { get; private set; }
    public PersonalCalendarSettings PersonalCalendars { get; private set; } = new();
    public string? PersonalMessage { get => Shown(field); private set; }
    public PersonalCalendarStatus PersonalStatus(Guid id) => _personalStatuses.GetValueOrDefault(id) ?? new();
    /// <summary>Shown calendars whose last attempt failed.</summary>
    public IReadOnlyList<PersonalCalendar> PersonalFailures => !PersonalCalendars.Active ? []
        : PersonalCalendars.Calendars.Where(calendar => calendar.Shown && PersonalStatus(calendar.Id).Failure is not null).ToArray();
    /// <summary>Completes when the running updates of the calendars have ended.</summary>
    internal Task PersonalSettled => _personalRefresh;

    /// <summary>The user's events on a day; none while the link is off.</summary>
    public IReadOnlyList<PersonalEventItem> PersonalItems(DateOnly day) => PersonalWeek(day).Days[day.SchoolWeekday() - 1];
    /// <summary>False when the calendars hold more events in this week than the app lists.</summary>
    public bool PersonalWeekComplete(DateOnly day) => PersonalWeek(day).Complete;
    private (IReadOnlyList<PersonalEventItem>[] Days, bool Complete) PersonalWeek(DateOnly day)
    {
        var monday = day.Monday();
        if (_personalWeeks.TryGetValue(monday, out var week)) return week;
        var events = new List<PersonalEvent>(); var complete = true;
        if (PersonalCalendars.Active && !Locked)
            foreach (var calendar in PersonalCalendars.Calendars.Where(calendar => calendar.Shown))
            {
                if (!_personalFiles.TryGetValue(calendar.Id, out var file)) continue;
                var found = file.Events(calendar.Id.ToString("N"), calendar.Name, PersonalColor(calendar), monday, monday.AddDays(7));
                events.AddRange(found.Events); complete &= found.Complete;
            }
        week = (Enumerable.Range(0, 7).Select(offset => PersonalEventDay.Items(events, monday.AddDays(offset))).ToArray(), complete);
        if (_personalWeeks.Count >= 8) _personalWeeks.Clear();
        return _personalWeeks[monday] = week;
    }
    public PersonalEventColor PersonalColor(PersonalCalendar calendar) => PersonalCalendar.Rgb(calendar.Color)
        ?? _personalFiles.GetValueOrDefault(calendar.Id)?.Color ?? PersonalCalendar.Rgb(PersonalCalendar.Colors[0].Key)!;
    /// <summary>Whether the calendar names a color of its own.</summary>
    public bool HasOwnColor(Guid id) => _personalFiles.GetValueOrDefault(id)?.Color is not null;

    private static PersonalCalendarSettings SafeNames(PersonalCalendarSettings settings) => settings with
    {
        Calendars = settings.Calendars.Select(calendar => calendar with
        {
            Name = CalendarAddress.Hide(calendar.Name, calendar.Address).Trim() is { Length: > 0 and <= PersonalCalendar.MaximumName } safe ? safe : Tr("カレンダー")
        }).ToArray()
    };
    private static string DeletionWarning => Key("保存済みの予定の一部を削除できませんでした。次の起動時または設定変更時に、もう一度削除します。");

    private async Task LoadPersonalEventsAsync(CancellationToken token)
    {
        await _personalEdits.WaitAsync(token);
        try
        {
            if (PersonalStorage == PersonalCalendarStorage.Ready || Locked) return;
            var settings = SafeNames(await Task.Run(() => _personalStore.LoadAsync(token), token));
            var cleaned = await Task.Run(() => _personalStore.DeleteContents(settings.Enabled ? settings.Calendars.Select(item => item.Id) : []), token);
            var files = new List<(Guid, CalendarFile?, PersonalCalendarStatus)>();
            if (settings.Enabled)
                foreach (var calendar in settings.Calendars)
                    if (await Task.Run(() => _personalStore.LoadContentAsync(calendar.Id, token), token) is { } saved)
                        try
                        {
                            var file = await Task.Run(() => ParsePersonalCalendar(calendar, saved, token), token);
                            files.Add((calendar.Id, file, new(saved.FetchedAt, null, file.Count, file.Unreadable)));
                        }
                        catch (CalendarFileException error) { files.Add((calendar.Id, null, new(Failure: Tr(error.Message)))); }
            if (Locked) return;
            PersonalCalendars = settings; PersonalStorage = PersonalCalendarStorage.Ready; PersonalMessage = cleaned ? null : DeletionWarning;
            foreach (var (id, file, status) in files) { if (file is not null) _personalFiles[id] = file; _personalStatuses[id] = status; }
        }
        catch (PersonalCalendarStore.ReadException error)
        {
            PersonalStorage = PersonalCalendarStorage.Unavailable;
            PersonalMessage = error.Message + "登録は変更していません。";
        }
        finally { _personalWeeks.Clear(); _personalEdits.Release(); }
    }
    public async Task RetryPersonalEventsAsync()
    {
        await LoadPersonalEventsAsync(CancellationToken.None);
        SnapshotChanged?.Invoke(); RefreshPersonalEvents(force: false);
    }
    public async Task ResetPersonalEventsAsync()
    {
        await _personalEdits.WaitAsync();
        try
        {
            if (PersonalStorage != PersonalCalendarStorage.Unavailable || Locked) return;
            await Task.Run(_personalStore.Reset);
            PersonalCalendars = new(); PersonalStorage = PersonalCalendarStorage.Ready; PersonalMessage = Key("個人予定の設定を初期化しました。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { PersonalMessage = Key("個人予定の設定を初期化できませんでした。もう一度お試しください。"); }
        finally { _personalWeeks.Clear(); _personalEdits.Release(); }
        SnapshotChanged?.Invoke();
    }

    /// <summary>Takes every event and registration out of memory, for example while Windows is locked.</summary>
    private void ClearPersonalEvents()
    {
        CancelPersonalUpdates();
        PersonalStorage = PersonalCalendarStorage.Unloaded; PersonalCalendars = new(); PersonalMessage = null;
        _personalFiles.Clear(); _personalStatuses.Clear(); _personalAttempts.Clear(); _personalWeeks.Clear();
    }
    private void CancelPersonalUpdates()
    {
        _personalSession.Cancel(); _personalSession = new(); _personalRequests.Clear();
        foreach (var (id, status) in _personalStatuses.ToArray()) if (status.Updating) _personalStatuses[id] = status with { Updating = false };
    }

    /// <summary>Changes the choices. False means that nothing has changed.</summary>
    public async Task<bool> SavePersonalCalendarsAsync(Func<PersonalCalendarSettings, PersonalCalendarSettings> edit)
    {
        PersonalCalendarSettings previous; var published = false;
        await _personalEdits.WaitAsync();
        try
        {
            if (PersonalStorage != PersonalCalendarStorage.Ready || Locked) return false;
            previous = PersonalCalendars; var next = edit(previous);
            if (next.Calendars.Any(calendar => string.IsNullOrWhiteSpace(calendar.Name))) return false;
            next = SafeNames(next);
            // Do not adopt files left over from an earlier failed disable.
            if (!previous.Enabled && next.Enabled && !await Task.Run(() => _personalStore.DeleteContents([])))
            { PersonalMessage = DeletionWarning; return false; }
            using var waiting = await WaitForOfflineWriteAsync();
            await _personalStore.SaveAsync(next);
            if (Locked) return false;
            PersonalCalendars = next; PersonalMessage = null;
            var kept = next.Enabled ? next.Calendars.Select(calendar => calendar.Id).ToHashSet() : [];
            foreach (var id in _personalFiles.Keys.Union(_personalStatuses.Keys).Where(id => !kept.Contains(id)).ToArray())
            { _personalRequests.Remove(id); _personalFiles.Remove(id); _personalStatuses.Remove(id); _personalAttempts.Remove(id); }
            foreach (var hidden in next.Calendars.Where(calendar => !calendar.Shown))
            {
                _personalRequests.Remove(hidden.Id);
                if (_personalStatuses.TryGetValue(hidden.Id, out var status)) _personalStatuses[hidden.Id] = status with { Updating = false };
            }
            if (previous.Enabled && !next.Enabled) CancelPersonalUpdates();
            _personalWeeks.Clear(); SnapshotChanged?.Invoke(); published = true;
            if (!await Task.Run(() => _personalStore.DeleteContents(kept)))
            { published = false; PersonalMessage = DeletionWarning; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        { PersonalMessage = Key("個人予定の設定を保存できませんでした。前の設定を保持しています。"); return false; }
        finally { _personalEdits.Release(); if (!published) SnapshotChanged?.Invoke(); }
        RefreshPersonalEvents(force: false);
        return true;
    }
    public Task<bool> EditPersonalCalendarAsync(Guid id, Func<PersonalCalendar, PersonalCalendar> edit) =>
        SavePersonalCalendarsAsync(settings => settings with { Calendars = settings.Calendars.Select(calendar => calendar.Id == id ? edit(calendar) : calendar).ToArray() });
    public Task<bool> RemovePersonalCalendarAsync(Guid id) =>
        SavePersonalCalendarsAsync(settings => settings with { Calendars = settings.Calendars.Where(calendar => calendar.Id != id).ToArray() });

    public Task<string?> AddPersonalAddressAsync(string text, string name, CancellationToken token = default) =>
        CalendarAddress.TryRead(text, out var address, out var error) ? AddPersonalCalendarAsync(new(Guid.NewGuid(), "") { Address = address.AbsoluteUri }, name, token) : Task.FromResult<string?>(error);
    public Task<string?> AddPersonalFileAsync(string path, CancellationToken token = default) => AddPersonalCalendarAsync(new(Guid.NewGuid(), "") { File = path }, "", token);
    /// <summary>Reads the calendar first and registers it only when that works. Returns what went wrong, or null.</summary>
    private async Task<string?> AddPersonalCalendarAsync(PersonalCalendar calendar, string name, CancellationToken token)
    {
        string? Refused() => Locked ? Tr("Windowsのロック中は個人予定を利用できません。")
            : PersonalStorage != PersonalCalendarStorage.Ready ? Tr("個人予定の設定を利用できません。")
            : !PersonalCalendars.Enabled ? Tr("先に「カレンダーを表示」をオンにしてください。")
            : PersonalCalendars.Calendars.Count >= PersonalCalendarSettings.MaximumCalendars ? Trf($"登録できるカレンダーは{PersonalCalendarSettings.MaximumCalendars}件までです。")
            : PersonalCalendars.Calendars.Any(other => calendar.Address is not null ? CalendarAddress.SameDestination(other.Address, calendar.Address) : string.Equals(other.File, calendar.File, StringComparison.OrdinalIgnoreCase)) ? Tr("このカレンダーは登録済みです。") : null;
        name = CalendarAddress.Hide(name, calendar.Address).Trim();
        if (name.Length > 0 && !PersonalCalendar.ValidName(name)) return Trf($"名前は{PersonalCalendar.MaximumName}文字以内で入力してください。");
        if (Refused() is { } refused) return refused;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token, _personalSession.Token);
        try
        {
            var (saved, file) = await ReadPersonalCalendarAsync(calendar, null, session.Token);
            await _personalEdits.WaitAsync(session.Token);
            try
            {
                if (Refused() is { } changed) return changed;
                session.Token.ThrowIfCancellationRequested();
                if (name.Length == 0) name = file.Name ?? Path.GetFileNameWithoutExtension(calendar.Source);
                if (name.Length > PersonalCalendar.MaximumName) name = name[..PersonalCalendar.MaximumName].Trim();
                calendar = calendar with { Name = PersonalCalendar.ValidName(name) ? name : Tr("カレンダー"), Color = file.Color is null ? PersonalCalendars.NextColor() : PersonalCalendar.OwnColor };
                var next = PersonalCalendars with { Calendars = [.. PersonalCalendars.Calendars, calendar] };
                await Task.Run(() => _personalStore.RegisterAsync(next, calendar.Id, saved, session.Token), session.Token);
                // After commit, unlock will reload the registration even if the window just locked.
                if (Locked || PersonalStorage != PersonalCalendarStorage.Ready) return null;
                PersonalCalendars = next; PersonalMessage = null; KeepPersonalContent(calendar.Id, saved, file);
                return null;
            }
            finally { _personalEdits.Release(); SnapshotChanged?.Invoke(); }
        }
        catch (Exception error) when (error is CalendarSourceException or CalendarFileException) { return Tr(error.Message); }
        catch (OperationCanceledException) { return Tr("追加を中止しました。"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        { return Tr("カレンダーを保存できませんでした。もう一度お試しください。"); }
    }
    private async Task<(SavedCalendar, CalendarFile)> ReadPersonalCalendarAsync(PersonalCalendar calendar, SavedCalendar? saved, CancellationToken token)
    {
        SavedCalendar content;
        if (calendar.File is { } path) content = await _calendarFeeds.ReadFileAsync(path, token);
        else if (OfflineTest && !_statusNetwork) throw new CalendarSourceException("オフライン検証中は通信しません。");
        else content = await _calendarFeeds.DownloadAsync(new(calendar.Address!), saved, token);
        var retained = content.Content;
        var file = await Task.Run(() => ParsePersonalCalendar(calendar, content, token, bytes => retained = bytes), token);
        return (content with { Content = retained }, file);
    }
    private static CalendarFile ParsePersonalCalendar(PersonalCalendar calendar, SavedCalendar saved, CancellationToken token, Action<byte[]>? keep = null)
    {
        var file = CalendarFile.Parse(saved.Content, token, calendar.Address, keep);
        if (file.Count == 0 && file.Unreadable > 0) throw new CalendarFileException("予定を1件も読み取れませんでした。カレンダーの内容を確認してください。");
        return file;
    }
    private void KeepPersonalContent(Guid id, SavedCalendar saved, CalendarFile file)
    {
        _personalFiles[id] = file; _personalStatuses[id] = new(saved.FetchedAt, null, file.Count, file.Unreadable);
        _personalAttempts[id] = _clock.GetUtcNow(); _personalWeeks.Clear();
    }

    /// <summary>Reads the shown calendars again. Without force, only those not tried for a while.</summary>
    public void RefreshPersonalEvents(bool force)
    {
        if (Locked || PersonalStorage != PersonalCalendarStorage.Ready || !PersonalCalendars.Enabled) return;
        var now = _clock.GetUtcNow();
        var due = PersonalCalendars.Calendars.Where(calendar => calendar.Shown && !PersonalStatus(calendar.Id).Updating
            && (force || !_personalAttempts.TryGetValue(calendar.Id, out var attempt) || now - attempt >= PersonalInterval || now < attempt)).ToArray();
        if (due.Length == 0) return;
        foreach (var calendar in due) { _personalAttempts[calendar.Id] = now; _personalStatuses[calendar.Id] = PersonalStatus(calendar.Id) with { Updating = true }; }
        var token = _personalSession.Token;
        _personalRefresh = Task.WhenAll(due.Select(calendar => UpdatePersonalCalendarAsync(calendar, token)).Prepend(_personalRefresh));
        PersonalStatusChanged?.Invoke();
    }
    /// <summary>Only the state of the updates has changed, not the shown events.</summary>
    public event Action? PersonalStatusChanged;
    private async Task UpdatePersonalCalendarAsync(PersonalCalendar calendar, CancellationToken token)
    {
        var request = _personalRequests[calendar.Id] = ++_nextPersonalRequest;
        bool Current() => !token.IsCancellationRequested && PersonalCalendars.Enabled && _personalRequests.GetValueOrDefault(calendar.Id) == request
            && PersonalCalendars.Calendars.Any(other => other.Id == calendar.Id && other.Shown);
        string? failure = null; var shown = false;
        try
        {
            var previous = await Task.Run(() => _personalStore.LoadContentAsync(calendar.Id, token), token);
            // Without readable events there is nothing that an unchanged answer could keep.
            var (saved, file) = await ReadPersonalCalendarAsync(calendar, _personalFiles.ContainsKey(calendar.Id) ? previous : null, token);
            await _personalEdits.WaitAsync(token);
            try
            {
                // The calendar may have been removed or hidden while it was read.
                if (!Current()) return;
                shown = previous is null || !_personalFiles.ContainsKey(calendar.Id) || !saved.Content.AsSpan().SequenceEqual(previous.Content);
                await Task.Run(() => _personalStore.SaveContentAsync(calendar.Id, saved, token), token);
                if (token.IsCancellationRequested) return;
                shown |= PersonalStatus(calendar.Id).Failure is not null;
                KeepPersonalContent(calendar.Id, saved, file);
            }
            finally { _personalEdits.Release(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is CalendarSourceException or CalendarFileException) { failure = Tr(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        { failure = Tr("カレンダーを保存できませんでした。もう一度お試しください。"); }
        if (failure is not null)
        {
            await _personalEdits.WaitAsync(CancellationToken.None);
            try
            {
                if (!Current() || !_personalStatuses.TryGetValue(calendar.Id, out var status)) return;
                shown = status.Failure is null;
                _personalStatuses[calendar.Id] = status with { Failure = failure, Updating = false };
            }
            finally { _personalEdits.Release(); }
        }
        if (shown) SnapshotChanged?.Invoke(); else PersonalStatusChanged?.Invoke();
    }
}
