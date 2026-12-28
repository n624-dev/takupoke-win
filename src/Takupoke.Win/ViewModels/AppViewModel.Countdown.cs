using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.Platform;

namespace Takupoke.Win.ViewModels;

/// <summary>A change to the progress origin of one exam. No date returns that exam to the automatic origin.</summary>
public sealed record CountdownOriginEdit(CountdownExamKey Key, DateOnly? Date);

public sealed partial class AppViewModel
{
    private readonly CountdownStore _countdownStore;
    private readonly CountdownReservations _countdownReservations;
    private readonly SemaphoreSlim _countdownEdits = new(1, 1);
    private readonly SemaphoreSlim _countdownNotices = new(1, 1);
    private readonly Dictionary<int, SavedEventSourceStatus> _savedSourceStatuses = [];
    private CountdownEventIndex _countdownEvents = CountdownEventIndex.Empty;
    private IReadOnlyList<CountdownCustomOrigin>? _classOrigins;
    private bool _classOriginsDamaged;
    private bool _countdownEventsLoaded;
    private DateTimeOffset _nextCountdownCheck;
    private DateTimeOffset? _countdownExpiry;
    private DateOnly _countdownDay;
    private long _countdownRevision;
    private Task _countdownWork = Task.CompletedTask;

    public CountdownStorageState CountdownStorage { get; private set; }
    public CountdownLibrary Countdown { get; private set; } = new();
    public CountdownResult CountdownResult { get; private set; } = CountdownResult.Empty;
    public string? CountdownMessage { get => Shown(field); private set; }
    public IReadOnlyDictionary<(Guid Id, string Target), string> CountdownNoticeStatuses { get; private set; } = new Dictionary<(Guid, string), string>();
    public IReadOnlyList<CountdownPublicEvent> CountdownEvents => _countdownEvents.Events;
    public bool HasIdentifiedEvents(int year) => _countdownEvents.CompleteYears.Contains(year);
    public bool CountdownLoading => CountdownStorage == CountdownStorageState.Unloaded || CountdownStorage == CountdownStorageState.Ready && !_countdownEventsLoaded;
    public event Action<Guid, string>? CountdownActivated;
    /// <summary>Completes when Windows has been asked for the latest plan.</summary>
    internal Task CountdownSettled => _countdownWork;

    private async Task LoadCountdownAsync(CancellationToken token)
    {
        if (CountdownStorage == CountdownStorageState.Ready) return;
        try
        {
            Countdown = await _countdownStore.LoadAsync(token);
            CountdownStorage = CountdownStorageState.Ready; CountdownMessage = null;
        }
        catch (CountdownStore.ReadException error)
        {
            CountdownStorage = error.State;
            CountdownMessage = Key("保存したカウントダウンを読み込めません。このPC内の登録は保持しています。");
        }
    }
    private async Task LoadClassOriginsAsync(SchoolLease lease, CancellationToken token)
    {
        var epoch = PrivateEpoch;
        var entries = await CountdownClassOrigins.LoadAsync(_school, lease, token, Countdown.OriginRevision);
        if (Locked || epoch != PrivateEpoch) throw new OperationCanceledException();
        _classOrigins = entries; _classOriginsDamaged = entries is null;
    }
    public async Task RetryCountdownAsync()
    {
        await _countdownEdits.WaitAsync();
        try
        {
            await LoadCountdownAsync(CancellationToken.None);
            if (CountdownStorage == CountdownStorageState.Ready && !Locked && _displayPeriod is { } period)
            {
                var lease = await _school.BeginAsync();
                if (lease.Period == period) await LoadClassOriginsAsync(lease, CancellationToken.None);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { _classOrigins = null; _classOriginsDamaged = false; }
        finally { _countdownEdits.Release(); }
        RefreshCountdown(); SnapshotChanged?.Invoke();
    }
    public async Task ResetCorruptCountdownAsync()
    {
        await _countdownEdits.WaitAsync();
        try
        {
            if (CountdownStorage != CountdownStorageState.Corrupt) return;
            var reset = await _countdownStore.PreserveCorruptFileAndResetAsync();
            var withdrawn = !reset || await ClearCountdownNoticesAsync();
            await LoadCountdownAsync(CancellationToken.None);
            if (reset && CountdownStorage == CountdownStorageState.Ready) CountdownMessage = withdrawn
                ? Key("元のファイルを保全して、カウントダウンを初期化しました。")
                : Key("元のファイルを保全して初期化しました。以前の予約済み通知は確認できていません。");
        }
        catch (Exception error) when (error is CountdownStore.ReadException or IOException or UnauthorizedAccessException or InvalidDataException)
        { CountdownMessage = Key("初期化できませんでした。元のファイルを保持しています。"); }
        finally { _countdownEdits.Release(); }
        RefreshCountdown(); SnapshotChanged?.Invoke();
    }
    /// <summary>Withdraws reservations whose settings cannot be read, without touching the file.</summary>
    public async Task StopCountdownNoticesAsync()
    {
        if (CountdownStorage is not (CountdownStorageState.Unavailable or CountdownStorageState.Corrupt)) return;
        CountdownMessage = await ClearCountdownNoticesAsync()
            ? Key("予約済みのカウントダウン通知を取り消しました。元のファイルは保持しています。")
            : Key("予約済みのカウントダウン通知を確認できません。もう一度お試しください。");
        SnapshotChanged?.Invoke();
    }
    private async Task<bool> ClearCountdownNoticesAsync(bool privateOnly = false)
    {
        await _countdownNotices.WaitAsync();
        try { return await Task.Run(() => _countdownReservations.Clear(privateOnly)); }
        finally { _countdownNotices.Release(); }
    }

    public Task<bool> SaveCountdownAsync(CountdownRegistration registration, CountdownLibrary? opened = null) =>
        EditCountdownAsync(library => library.Saving(registration), opened ?? Countdown, registration.Id);
    public Task<bool> DeleteCountdownAsync(Guid id, CountdownLibrary? opened = null) =>
        EditCountdownAsync(library => library.Deleting(id), opened ?? Countdown, id);

    private bool CurrentCountdown(CountdownLibrary opened, Guid? id = null)
    {
        if (id is { } item
            ? ReferenceEquals(opened.Registrations.FirstOrDefault(entry => entry.Id == item), Countdown.Registrations.FirstOrDefault(entry => entry.Id == item))
            : ReferenceEquals(opened.Automatic, Countdown.Automatic)) return true;
        CountdownMessage = Key("編集中にカウントダウンが変更されました。開き直してください。");
        return false;
    }

    private async Task<bool> EditCountdownAsync(Func<CountdownLibrary, CountdownLibrary> edit, CountdownLibrary? opened = null, Guid? id = null)
    {
        await _countdownEdits.WaitAsync();
        try
        {
            if (CountdownStorage != CountdownStorageState.Ready || opened is not null && !CurrentCountdown(opened, id)) return false;
            var next = edit(Countdown);
            using var waiting = await WaitForOfflineWriteAsync();
            await _countdownStore.SaveAsync(next);
            Countdown = next; CountdownMessage = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { CountdownMessage = Key("カウントダウンを保存できません。前の設定を保持しています。"); return false; }
        finally { _countdownEdits.Release(); }
        RefreshCountdown(); SnapshotChanged?.Invoke();
        return true;
    }
    public async Task<bool> SaveCountdownAutomaticAsync(CountdownAutomatic automatic, CountdownOriginEdit? edit = null, CountdownLibrary? opened = null)
    {
        opened ??= Countdown;
        await _countdownEdits.WaitAsync();
        IReadOnlyList<CountdownCustomOrigin>? pending = null;
        var revision = Countdown.OriginRevision;
        var context = SelectionContext;
        try
        {
            if (CountdownStorage != CountdownStorageState.Ready || !CurrentCountdown(opened)) return false;
            automatic = automatic with { CustomOrigins = Countdown.Automatic.CustomOrigins };
            if (edit is not null)
            {
                var current = PreviewCountdownAutomatic(automatic)?.ExamProgress;
                if (current is null || current.Key != edit.Key) { CountdownMessage = Key("対象の試験が変わりました。起点日を選び直してください。"); return false; }
                if (edit.Date >= current.Goal) { CountdownMessage = Key("進捗の起点日は、目標日より前に設定してください。"); return false; }
                if (!edit.Key.IsPrivate) automatic = automatic with { CustomOrigins = CountdownCustomOrigin.Replacing(automatic.CustomOrigins, edit.Key, edit.Date) };
                else
                {
                    // Damaged origins are kept aside when the user chooses a new one; nothing else replaces them.
                    if ((_classOrigins ?? (_classOriginsDamaged ? [] : null)) is not { } saved) { CountdownMessage = Key("この試験の起点日の保存先を確認できません。しばらく待って再試行してください。"); return false; }
                    // An origin set before the exam period was known describes just this day; the period replaces it.
                    var next = edit.Key.Exam is null ? saved : CountdownCustomOrigin.Replacing(saved, new(null, edit.Key.Scope, current.Goal), null);
                    next = CountdownCustomOrigin.Replacing(next, edit.Key, edit.Date);
                    var lease = await _school.BeginAsync();
                    if (context != SelectionContext || lease.Period != context.Period || Locked) throw new OperationCanceledException();
                    if (_classOriginsDamaged) await _school.KeepDamagedAsync(lease, CountdownClassOrigins.Key);
                    revision = Guid.NewGuid();
                    await _school.WriteAsync(lease, CountdownClassOrigins.Key, new CountdownClassOrigins(saved, revision, next));
                    if (context != SelectionContext || Locked) throw new OperationCanceledException();
                    pending = next;
                }
            }
            var library = Countdown with { Automatic = automatic, OriginRevision = revision };
            await _countdownStore.SaveAsync(library);
            Countdown = library; CountdownMessage = null;
            if (pending is not null && context == SelectionContext && !Locked) { _classOrigins = pending; _classOriginsDamaged = false; }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CountdownMessage = Key("カウントダウンを保存できません。前の設定を保持しています。"); return false;
        }
        finally { _countdownEdits.Release(); }
        RefreshCountdown(); SnapshotChanged?.Invoke();
        return true;
    }
    public CountdownCard? PreviewCountdownAutomatic(CountdownAutomatic draft)
    {
        var card = CountdownStorage != CountdownStorageState.Ready || !draft.Enabled ? null
            : CountdownEvaluator.Preview(Countdown, draft with { CustomOrigins = Countdown.Automatic.CustomOrigins }, CountdownInputs(), Today);
        return card?.Availability.AllowsNotification() == false ? card with { ExamProgress = null } : card;
    }
    /// <summary>False when the saved origins of class exams could not be read.</summary>
    public bool CountdownClassOriginsReadable => _classOrigins is not null;
    /// <summary>The saved origins cannot be used, but a new one can replace them.</summary>
    public bool CountdownClassOriginsDamaged => _classOriginsDamaged;

    private CountdownInputs CountdownInputs() => new(_countdownEvents, CountdownEvidence, year =>
        !_countdownEventsLoaded ? CountdownCoverage.Checking
            : _eventDirectoryFailed || _eventReadFailures.Contains(year) || _failedEventUpdateYears.Contains(year) ? CountdownCoverage.Unavailable
            : CountdownCoverage.Missing,
        new(Preferences.SelectedClasses, Preferences.International, new LessonVisibility(Preferences).ArtRevision), CountdownExams(), _classOrigins);
    private (CountdownAvailability, DateTimeOffset?) CountdownEvidence(int year) => EventRecords.TryGetValue(year, out var saved)
        ? (_sourceObservations.GetValueOrDefault(year) ?? new(_savedSourceStatuses.GetValueOrDefault(year), false))
            .CountdownEvidence(saved, _sourceChecks.ContainsKey(year), _clock.GetUtcNow())
        : (CountdownAvailability.MissingYear, null);
    private bool AwaitingMigration(MaterialKind kind) => Materials.GetValueOrDefault(kind) is { Source: { } source } item
        && Takupoke.Infrastructure.Materials.MaterialCoordinator.NeedsMigration(source, item.Analysis, item.ParseAttempt, AnalysisYear);

    private CountdownExamSource CountdownExams()
    {
        var expiry = (_displayPeriod ?? SchoolDataPeriod.FromInstant(_clock.GetUtcNow())).EndsAt;
        if (_displayPeriod is null) return new(CountdownAvailability.Loading, expiry);
        var changes = Materials.GetValueOrDefault(MaterialKind.Changes);
        var changesConfirmed = changes is not { Damaged: true } && changes?.Source is null || HasCurrentAnalysis(MaterialKind.Changes);
        if (changes?.Source is null && changes?.AcquisitionAttempt?.Failure is not null) return new(CountdownAvailability.ChangesUnavailable, expiry);
        var exam = Materials.GetValueOrDefault(MaterialKind.Exam);
        var failed = exam?.Damaged == true || exam?.AcquisitionAttempt?.Failure is not null || exam?.ParseAttempt?.Failure is not null;
        if (exam?.Analysis?.Special is not { } special) return new(exam?.Source is null && !failed ? CountdownAvailability.NoDocument
            : failed ? CountdownAvailability.AnalysisFailed : CountdownAvailability.NotAnalysed, expiry);
        if (!AwaitingMigration(MaterialKind.Exam) && exam.Analysis.ParserVersion != Takupoke.Infrastructure.Materials.MaterialCoordinator.ParserVersion(MaterialKind.Exam))
            return new(CountdownAvailability.AnalysisFailed, expiry);
        return new(!changesConfirmed ? CountdownAvailability.ChangesUnconfirmed
            : HasCurrentAnalysis(MaterialKind.Exam) && !failed ? CountdownAvailability.Available : CountdownAvailability.PreviousResult,
            expiry, special.CoveredDates, HomeEngine, exam.Analysis.SourceDigest, changes?.Analysis?.SourceDigest ?? "", _namesRevision);
    }

    private async Task LoadCountdownEventsAsync(IReadOnlyDictionary<int, SavedEvents> records, CancellationToken token)
    {
        _countdownEvents = new(records.Values.SelectMany(saved => saved.Payload.CountdownEvents()),
            records.Where(item => item.Value.Payload.IdentifiedEvents is not null).Select(item => item.Key));
        // The last confirmed match keeps reservations valid until this start has checked again.
        foreach (var year in records.Keys)
            if (!_savedSourceStatuses.ContainsKey(year) && !_sourceObservations.ContainsKey(year))
                try { if (await _events.LoadSourceStatusAsync(year, token) is { } status) _savedSourceStatuses[year] = status; }
                catch (Exception error) when (error is not OperationCanceledException) { /* Without it the match is simply unconfirmed. */ }
        _countdownEventsLoaded = true;
    }
    private void ClearPrivateCountdown()
    {
        _classOrigins = null; _classOriginsDamaged = false;
        RefreshCountdown();
    }

    /// <summary>Resolves the items again and brings the Windows reservations in line.</summary>
    private void RefreshCountdown()
    {
        _countdownDay = Today;
        if (CountdownStorage != CountdownStorageState.Ready || !_countdownEventsLoaded) return;
        var followed = Countdown.Following(_countdownEvents);
        if (!ReferenceEquals(followed, Countdown)) _ = FollowPublishedDatesAsync();
        CountdownResult = CountdownEvaluator.Evaluate(Countdown, CountdownInputs(), Today);
        // Evaluate again when a confirmation expires, and after each notice so the shown count stays right.
        _countdownExpiry = CountdownResult.NotificationCards.Select(card => card.FreshUntil)
            .Concat(CountdownNotice.Planned(CountdownResult.NotificationCards, _clock.GetUtcNow()).Select(notice => (DateTimeOffset?)notice.FireAt)).Min();
        _countdownRevision++;
        if (_countdownWork.IsCompleted) _countdownWork = ReconcileCountdownAsync();
    }
    private Task FollowPublishedDatesAsync() => EditCountdownAsync(library => library.Following(_countdownEvents));
    private async Task ReconcileCountdownAsync()
    {
        long revision;
        IReadOnlyDictionary<(Guid, string), string> statuses;
        do
        {
            await _countdownNotices.WaitAsync();
            try
            {
                revision = _countdownRevision;
                var cards = CountdownResult.NotificationCards;
                var hold = (_displayPeriod is null || !PreferencesReady || AwaitingMigration(MaterialKind.Exam) || AwaitingMigration(MaterialKind.Changes)) && Countdown.Automatic is { Enabled: true, Mode: CountdownExamMode.SelectedClass, Preferences.Notifications: true };
                statuses = await Task.Run(() => _countdownReservations.Reconcile(cards, hold));
            }
            finally { _countdownNotices.Release(); }
        } while (revision != _countdownRevision);
        if (statuses.Count == CountdownNoticeStatuses.Count && statuses.All(item => CountdownNoticeStatuses.GetValueOrDefault(item.Key) == item.Value)) return;
        CountdownNoticeStatuses = statuses;
        SnapshotChanged?.Invoke();
    }

    private IEnumerable<int> CountdownNoticeYears() => CountdownResult.NotificationCards
        .Where(card => card.Preferences.Notifications).Select(card => card.Reference?.Year).OfType<int>().Distinct().Where(EventRecords.ContainsKey);
    private void CountdownTick(DateTimeOffset now)
    {
        if (_countdownDay != Today || now >= _countdownExpiry) RefreshCountdown();
        if (now < _nextCountdownCheck || AutomaticRefreshPaused || OfflineTest) return;
        _nextCountdownCheck = now.AddMinutes(15);
        foreach (var year in CountdownNoticeYears().ToArray()) _ = CheckEventSourceAsync(year);
    }
    /// <summary>The window check stops while the app is in the tray, but reserved notices still need a recent match.</summary>
    private async Task CheckCountdownSourcesAsync(CancellationToken token)
    {
        if (_eventSourceChecksActive) return;
        foreach (var year in CountdownNoticeYears().ToArray())
            _sourceObservations[year] = await _eventSourceChecker.CheckAsync(EventRecords[year], token: token);
    }
    private bool OpenCountdownLink(Uri uri)
    {
        if (!CountdownLink.TryRead(uri, out var id, out var target)) return false;
        CountdownActivated?.Invoke(id, target);
        return true;
    }
}
