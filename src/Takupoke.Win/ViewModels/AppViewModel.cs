using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Infrastructure.Storage;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Win.Platform;

namespace Takupoke.Win.ViewModels;

public sealed record MaterialSnapshot(SourceRecord? Source, MaterialAnalysis? Analysis, MaterialAttempt? ParseAttempt, MaterialAttempt? AcquisitionAttempt,
    /// <summary>The saved selection or result exists but cannot be read.</summary>
    bool Damaged = false)
{
    public bool NeedsAttention(MaterialKind kind, int? schoolYear = null) => Damaged || AcquisitionAttempt?.Failure is not null
        || ParseAttempt?.Failure is not null
        || Source is not null && !MaterialCoordinator.AnalysisMatches(Analysis, Source, kind, schoolYear);

    public string AnalysisStatus(MaterialKind kind, int? schoolYear = null)
    {
        if (Damaged) return Trf($"保存内容を読み込めません{(Analysis is null ? "" : Tr("（前回結果あり）"))}");
        if (Source is null) return Tr("未選択");
        var partial = Analysis?.IsPartial == true;
        var previous = Analysis is null ? "" : partial && Analysis.ScheduleChanges is not { Count: > 0 } ? Tr("（前回も対象クラス確認待ち）") : Tr("（前回結果あり）");
        if (AcquisitionAttempt?.Failure is not null) return Trf($"取得失敗{previous}");
        if (ParseAttempt?.Failure is not null && kind == MaterialKind.Changes && MaterialCoordinator.AnalysisMatches(Analysis, Source, kind, schoolYear))
            return partial ? Tr("一部確認待ち（再解析は失敗）") : Tr("解析済み（再解析は失敗）");
        if (ParseAttempt?.Failure is not null) return Trf($"解析失敗{previous}");
        return MaterialCoordinator.AnalysisMatches(Analysis, Source, kind, schoolYear)
            ? partial ? Tr("一部確認待ち") : Tr("解析済み") : Trf($"未解析{previous}");
    }
    public static string ParseReason(string failure) => failure.StartsWith('P') || failure == "limit"
        ? Trf($"PDFの{Tr(PdfParseException.StageLabel(failure))}を確認できませんでした。")
        : failure == Key("資料を解析できませんでした。正常な解析結果は保持しています。") ? Tr("資料を解析できませんでした。") : Tr(failure);

    /// <summary>The analysis status with its tone and what it means for the data in use.</summary>
    public StatusPresentation Presentation(MaterialKind kind, int? schoolYear)
    {
        if (Damaged) return new(AnalysisStatus(kind, schoolYear), StatusTone.Attention,
            Source is null ? Tr("資料を選び直してください。") : Tr("更新を確認するか、もう一度解析してください。"), Analysis is null ? DataUpdateState.Unavailable : DataUpdateState.Failed);
        if (Source is null)
            return AcquisitionAttempt?.Failure is { } missing ? new(Tr("取得できませんでした"), StatusTone.Attention, Tr(missing), DataUpdateState.Unavailable)
                : new(Tr("未選択"), StatusTone.Neutral, null, DataUpdateState.Unused);
        var title = AnalysisStatus(kind, schoolYear); var current = MaterialCoordinator.AnalysisMatches(Analysis, Source, kind, schoolYear);
        var saved = Analysis is not null && !(Analysis.IsPartial && Analysis.ScheduleChanges is not { Count: > 0 });
        if (AcquisitionAttempt?.Failure is not null || ParseAttempt?.Failure is not null || !current)
            return new(title, StatusTone.Attention, AcquisitionAttempt?.Failure is { } failed ? Tr(failed) : ParseAttempt?.Failure is { } reason ? ParseReason(reason) : null, saved ? DataUpdateState.Failed : DataUpdateState.Unavailable);
        return Analysis!.IsPartial ? new(title, StatusTone.Attention, saved ? Tr("確定済みの時間割変更を使用できます。") : Tr("現在の資料の対象クラスを確認中です。"), DataUpdateState.Unconfirmed)
            : new(title, StatusTone.Good, null, DataUpdateState.Confirmed);
    }
}

public sealed partial class AppViewModel : ObservableObject, IAsyncDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly SemaphoreSlim _preferenceOperations = new(1, 1);
    private readonly object _notificationResets = new();
    private Task _resetWork = Task.CompletedTask;
    private CancellationTokenSource _session = new();
    private readonly HttpClient _http;
    private readonly SchoolDataStore _school;
    private readonly PreferencesStore _preferences;
    private readonly PublicEventsStore _events;
    private readonly ApiClient _api;
    private readonly EventSourceChecker _eventSourceChecker;
    private readonly TimeProvider _clock;
    private readonly SharedDataUpdater _shared;
    private readonly DepartmentSyllabusUpdater _departmentSyllabus;
    private readonly MaterialCoordinator _materials;
    private readonly SourceWatcher _watcher = new();
    private readonly BrowserAuthenticator _authentication;
    private readonly WindowsNotifications _notificationSink;
    private readonly NotificationCoordinator _notifications;
    private readonly DispatcherQueueTimer _timer;
    private SchoolDataPeriod? _displayPeriod;
    private SchoolDataPeriod? _lastLoadedPeriod;
    public bool PeriodChangedNotice { get; private set; }
    public void DismissPeriodNotice() => PeriodChangedNotice = false;
    public bool RetentionReadFailed { get; private set; }
    private string _status = "";
    private string _operationStatus = Tr("読み込み中です。");
    private DateTimeOffset _statusUntil;
    private DateTimeOffset _lastAutomaticCheck;
    private int _activeOperations;
    private TaskCompletionSource? _idle;
    private long _refreshGeneration;
    private readonly Dictionary<MaterialKind, TaskCompletionSource<MaterialResult?>> _selections = [];
    public bool ReadingFile(MaterialKind kind) => _materials.Reading(kind);
    internal TimeSpan FileReadTimeout { get => _materials.ReadTimeout; set => _materials.ReadTimeout = value; }
    private bool _busy;
    private bool _pendingRefresh;
    private long _notificationReset;
    private long _clearedNotificationReset;
    public bool RetentionRecoveryNeeded { get; private set; }
    internal Task NotificationRecovery { get; private set; } = Task.CompletedTask;
    private bool _protocolRegistered;
    private enum RefreshPause { None, Temporary, Retention, User }
    private RefreshPause _refreshPause;
    public bool AutomaticRefreshPaused => _refreshPause != RefreshPause.None;
    public bool Locked { get; private set; }
    public long PrivateEpoch { get; private set; }
    public string Status { get => _status; private set { _statusUntil = _clock.GetUtcNow().AddSeconds(5); SetProperty(ref _status, value); } }
    public string OperationStatus { get => _operationStatus; private set => SetProperty(ref _operationStatus, value); }
    public void DismissStatus() => Status = "";
    internal void ReportWriteFailure(string message) => Status = message;

    // Windows automation can hold the real write inside its edit lock while it operates the window.
    private async Task<IDisposable?> WaitForOfflineWriteAsync()
    {
        if (!OfflineTest) return null;
        var path = Path.Combine(Root, "hold-write");
        if (!File.Exists(path)) return null;
        var waiting = new FileStream(path + ".waiting", FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.DeleteOnClose);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (File.Exists(path) && elapsed.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(50);
        return waiting;
    }
    public bool Busy { get => _busy; private set => SetProperty(ref _busy, value); }
    public bool OfflineTest { get; } = Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE") == "1";
    public string Root { get; }
    public string? RootMigrationMessage { get; }
    /// <summary>Messages that stay on the page are kept as written in the code, so they follow a change of the display language.</summary>
    private static string? Shown(string? message) => message is null ? null : Tr(message);
    public string? PlatformMessage { get => Shown(field); private set; }
    public UserPreferences Preferences { get; private set; } = new();
    public bool PreferencesReady { get; private set; }
    public ScheduleData Data { get; private set; } = new();
    public MappingRules? Mappings { get; private set; }
    public LinksPayload? Links { get; private set; }
    public IReadOnlyDictionary<MaterialKind, MaterialSnapshot> Materials { get; private set; } = new Dictionary<MaterialKind, MaterialSnapshot>();
    private RevisionCheckResult _revisionChecks = RevisionCheckResult.Empty;
    public IReadOnlyDictionary<DataSet, RevisionResult> Revisions => _revisionChecks.Revisions;
    /// <summary>Both kinds of syllabus data are one item here.</summary>
    public IReadOnlyDictionary<DataSet, ApiFailure> RevisionFailures => DepartmentSyllabusFailure is { } failure && !_revisionChecks.Failures.ContainsKey(DataSet.Syllabus)
        ? _revisionChecks.Failures.Append(new(DataSet.Syllabus, failure)).ToDictionary() : _revisionChecks.Failures;
    public IReadOnlyList<int> SavedEventYears { get; private set; } = [];
    public IReadOnlyDictionary<int, SavedEvents> EventRecords { get; private set; } = new Dictionary<int, SavedEvents>();
    public bool HasCurrentAnalysis(MaterialKind kind) => Materials.TryGetValue(kind, out var item)
        && MaterialCoordinator.AnalysisMatches(item.Analysis, item.Source, kind,
            ChangeNormalizer.EffectiveSchoolYear(Preferences.DefaultSchoolYear, Today));
    public DateOnly Today => SchoolDate.InJapan(_clock.GetUtcNow());
    public DateOnly WeekStart { get; set; }
    private ScheduleData? _projectionData;
    private MappingRules? _projectionMappings;
    private SchedulePresentation? _presentation;
    private UserPreferences? _projectionPreferences;
    private LessonVisibility? _visibility;
    private readonly Dictionary<(bool Changes, bool International), TimetableEngine> _engines = [];
    public SchedulePresentation Presentation
    {
        get
        {
            if (!ReferenceEquals(_projectionPreferences, Preferences))
            {
                _projectionPreferences = Preferences;
                var visibility = new LessonVisibility(Preferences);
                if (_visibility?.ArtRevision != visibility.ArtRevision) _presentation = null;
                _visibility = visibility;
            }
            if (_presentation is null || !ReferenceEquals(_projectionData, Data) || !ReferenceEquals(_projectionMappings, Mappings))
            {
                _projectionData = Data; _projectionMappings = Mappings;
                _presentation = new(Data, Mappings, _visibility); _engines.Clear();
            }
            return _presentation;
        }
    }
    private TimetableEngine ProjectedEngine(bool home)
    {
        var presentation = Presentation;
        var key = (home || Preferences.IncludesChanges, Preferences.International);
        if (!_engines.TryGetValue(key, out var engine)) _engines[key] = engine = presentation.Engine(Preferences, home);
        return engine;
    }
    public TimetableEngine Engine => ProjectedEngine(home: false);
    public TimetableEngine HomeEngine => ProjectedEngine(home: true);
    public DateOnly NavigationAnchor { get; private set; }
    public event Action? SnapshotChanged;
    public event Action? ClockChanged;
    public event Action? HomeClockChanged;
    private readonly HomeActivityClock _homeClock = new();
    public void ConfigureHomeClock(IEnumerable<HomeActivityInterval> intervals) => _homeClock.Configure(_clock.GetUtcNow(), intervals);
    public event Action? PrivateDataCleared;
    public string NotificationStatus => _notificationSink.Status + (_notificationCheckFailed ? Tr("\n通知の確認を完了できませんでした。次の更新時にもう一度確認します。") : "");
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public AppViewModel(DispatcherQueue dispatcher) : this(dispatcher, new WindowsDpapiProtector()) { }
    internal AppViewModel(DispatcherQueue dispatcher, IKeyProtector protector, IFileIdentityProvider? identity = null, PublicEventsStore? events = null,
        HttpClient? network = null, Uri? apiBaseUri = null, TimeProvider? clock = null, Func<TimeSpan, CancellationToken, Task>? sourceDelay = null)
    {
        _dispatcher = dispatcher; _clock = clock ?? TimeProvider.System;
        _sourceDelay = sourceDelay ?? ((delay, token) => Task.Delay(delay, _clock, token)); _nextCheck = _clock.GetUtcNow().AddMinutes(15);
        var directory = OfflineTest
            ? new DataDirectoryResult(Environment.GetEnvironmentVariable("TAKUPOKE_DATA_ROOT") ?? throw new InvalidOperationException("CI data root is required."))
            : DataDirectory.Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Root = directory.Root; RootMigrationMessage = directory.Message;
        DisplayLanguage.Apply(PreferencesStore.SavedLanguage(Root));
        var offline = OfflineTest ? new OfflineTestNetwork(Root) : null;
        _http = network ?? (offline is not null ? new(offline) : ApiClient.CreateHttpClient());
        _school = new(Root, protector, _clock); _preferences = new(Root); _events = events ?? new(Root);
        _api = new(_http, apiBaseUri, _clock); _eventSourceChecker = new(_api, _events, _clock); _shared = new(_api, _school, _clock); _departmentSyllabus = new(_api, _school, _clock); _materials = new(_school, new(identity ?? new WindowsFileIdentity()), _clock);
        _materials.ReadStateChanged += kind => _dispatcher.TryEnqueue(() => StatusChanged?.Invoke());
        _statusClient = new(_http, _clock); _statusNetwork = !OfflineTest || network is not null;
        _authentication = new(new OidcClient(_http), offline is null ? null : offline.OpenBrowser);
        _authentication.ProgressChanged += value => OperationStatus = value;
        NavigationAnchor = Today; WeekStart = Today.DisplayWeekStart();
        _notificationSink = new(_clock);
        _notifications = new(_school, _notificationSink);
        _personalStore = new(Root, protector); _calendarFeeds = new(_http, _clock);
        _countdownStore = new(Root); _countdownReservations = new(new WindowsCountdownScheduler(OfflineTest), _clock);
        _notificationSink.Activated += notice => _dispatcher.TryEnqueue(() => OpenNotice(notice));
        _school.RetentionChanged += () => { Interlocked.Increment(ref _notificationReset); ClearPrivateData(); };
        _school.RetentionUnavailable += canRecover => { RetentionReadFailed = true; RetentionRecoveryNeeded = canRecover; ClearPrivateData(); };
        _watcher.Changed += () =>
        {
            var generation = System.Threading.Volatile.Read(ref _refreshGeneration);
            _dispatcher.TryEnqueue(() => { if (!AutomaticRefreshPaused && generation == _refreshGeneration) { if (Busy) _pendingRefresh = true; else _ = RefreshAutomaticallyAsync(force: true); } });
        };
        _timer = dispatcher.CreateTimer(); _timer.Interval = TimeSpan.FromSeconds(1); _timer.Tick += TimerTick;
        Program.ProtocolCallback = uri => _dispatcher.TryEnqueue(() => { if (!OpenCountdownLink(uri)) _authentication.HandleCallback(uri); }); Program.DrainCallbacks();
    }
    private DateTimeOffset _nextCheck;
    private DateTimeOffset? _retentionRetry;
    private void UpdateNavigationPeriod()
    {
        if (SchoolDataPeriod.FromInstant(NavigationAnchor.AtJapanTime()) == SchoolDataPeriod.FromInstant(_clock.GetUtcNow())) return;
        NavigationAnchor = Today;
        var bounds = Engine.ReachableWeeks(NavigationAnchor, Preferences.SelectedClasses);
        if (WeekStart < bounds.Lower || WeekStart > bounds.Upper) WeekStart = Today.Monday();
    }
    private DateOnly? _lastDay;
    private DateTimeOffset _lastClock;
    private long _operationGeneration;
    private void TimerTick(DispatcherQueueTimer sender, object args)
    {
        var now = _clock.GetUtcNow();
        TryRegisterNotifications();
        if (!Busy && Status.Length > 0 && now >= _statusUntil) DismissStatus();
        if (_displayPeriod is { } displayed && displayed != SchoolDataPeriod.FromInstant(now))
        {
            ClearPrivateData();
            UpdateNavigationPeriod();
            _ = _refreshPause == RefreshPause.User ? ReloadWhileStoppedAsync() : RefreshAsync();
            return;
        }
        UpdateNavigationPeriod();
        if (!Locked && !Busy && now >= _retentionRetry)
        {
            // Reopen local data even when the user has stopped file checks. A failed read schedules the next attempt.
            _retentionRetry = now.AddMinutes(1);
            _ = ReloadWhileStoppedAsync();
            return;
        }
        if (!AutomaticRefreshPaused && Preferences.KeepInTray && now >= _nextCheck) { _nextCheck = now.AddMinutes(15); _ = RefreshAutomaticallyAsync(force: true); }
        CountdownTick(now);
        if (_eventSourceChecksActive && !AutomaticRefreshPaused) RefreshPersonalEvents(force: false);
        if (_homeClock.Tick(now)) HomeClockChanged?.Invoke();
        if (_lastDay != Today || now - _lastClock >= TimeSpan.FromSeconds(15)) { _lastDay = Today; _lastClock = now; ClockChanged?.Invoke(); }
    }
    private void ClearPrivateData(bool retention = true)
    {
        if (retention)
        {
            _retentionRetry = _clock.GetUtcNow().AddMinutes(1);
            if (_refreshPause == RefreshPause.None) _refreshPause = RefreshPause.Retention;
            if (_displayPeriod is not null) Cancel();
        }
        PrivateEpoch++;
        _lastFileRuns.Clear();
        _homeClock.Clear(); _visibility = null; _projectionPreferences = null; _projectionData = null; _projectionMappings = null; _presentation = null; _engines.Clear();
        Data = Data with { Timetable = null, Changes = null, PendingChanges = null, PersonalChanges = null, Specials = null, Times = null };
        LinksRecord = CampusRecord = null; MappingRevision = "no-mapping"; _namesRevision = ""; TimesRecord = null; SyllabusRecord = null; _departmentSyllabus.Clear(); DamagedData = new HashSet<DataSet>(); Links = null; Mappings = null; Materials = new Dictionary<MaterialKind, MaterialSnapshot>(); _revisionChecks = RevisionCheckResult.Empty;
        _revisionTimes = []; SharedUpdateResults = []; SharedUpdateMessage = null; _adopted.Clear(); DismissStatus();
        _displayPeriod = null; NoticeDay = null; NoticeMessage = null; _watcher.Replace([], background: true);
        ClearPrivateCountdown(); ClearPdfRecovery();
        void Notify() { PrivateDataCleared?.Invoke(); SnapshotChanged?.Invoke(); }
        if (_dispatcher.HasThreadAccess) Notify(); else _dispatcher.TryEnqueue(Notify);
    }
    public async Task InitializeAsync()
    {
        await InitializeLocalAsync();
        await RefreshAfterInitializationAsync();
    }
    internal async Task InitializeLocalAsync()
    {
        await RunAsync(async token =>
        {
            await LoadPreferencesAsync(token);
            InitializePlatform();
            await LoadCountdownAsync(token);
            await LoadPersonalEventsAsync(token);
            await ReloadAsync(token);
        });
        _timer.Start();
    }
    internal async Task RefreshAfterInitializationAsync()
    {
        if (!OfflineTest) await RefreshAutomaticallyAsync(force: true);
    }
    private void InitializePlatform()
    {
        if (OfflineTest) return;
        if (!_protocolRegistered)
        {
            try { BrowserAuthenticator.RegisterProtocol(); _protocolRegistered = true; PlatformMessage = null; }
            catch { PlatformMessage = Key("ブラウザから認証結果を受け取る設定を登録できませんでした。アプリを起動し直してください。保存済みの資料は利用できます。"); }
        }
        if (!_statusLifetime.IsCancellationRequested && !_notificationSink.RegistrationPending) _notificationSink.Initialize();
    }
    private bool RetryRegistration(bool userRequested) => !_statusLifetime.IsCancellationRequested
        && _notificationSink.RegistrationPending && _notificationSink.Initialize(userRequested);

    internal void TryRegisterNotifications(bool userRequested = false)
    {
        if (!RetryRegistration(userRequested)) return;
        NotificationRecovery = RecoverNotificationsAsync();
        StatusChanged?.Invoke();
    }
    private async Task RecoverNotificationsAsync()
    {
        try
        {
            if (!Locked && _displayPeriod == SchoolDataPeriod.FromInstant(_clock.GetUtcNow()))
                await CheckNotificationsAsync(OperationToken());
        }
        catch (OperationCanceledException) { }
        catch { _notificationCheckFailed = true; }
        if (!_statusLifetime.IsCancellationRequested) StatusChanged?.Invoke();
    }
    private int ParserYear => ChangeNormalizer.EffectiveSchoolYear(Preferences.DefaultSchoolYear, Today)
        ?? throw new ChangeParseException(ChangeErrorCode.DefaultYear);
    private int ParserYearFor(MaterialKind kind) => kind == MaterialKind.Changes ? ParserYear : Today.SchoolYear();
    public Task RefreshAsync() => RefreshAsync(automatic: false);
    public Task RefreshAutomaticallyAsync(bool force = false)
    {
        if (!Locked && !AutomaticRefreshPaused) RefreshPersonalEvents(force: false);
        if (Locked || AutomaticRefreshPaused) return Task.CompletedTask;
        if (!force && DateTimeOffset.UtcNow - _lastAutomaticCheck < TimeSpan.FromMinutes(1))
            return OfflineTest ? Task.CompletedTask : CheckLinkRevisionAsync(includeSyllabus: true);
        if (Busy) { _pendingRefresh = true; return Task.CompletedTask; }
        _lastAutomaticCheck = DateTimeOffset.UtcNow;
        return RefreshAsync(automatic: true);
    }
    public Task ResumeAutomaticRefreshAsync(bool force = false, bool refresh = true)
    {
        if (Locked) return Task.CompletedTask;
        var stopped = _refreshPause == RefreshPause.User;
        force |= stopped;
        var cancelling = stopped && _session.IsCancellationRequested ? _idle?.Task : null;
        ResumeFileMonitoring();
        SnapshotChanged?.Invoke();
        if (!refresh) return Task.CompletedTask;
        return cancelling is null ? RefreshAutomaticallyAsync(force) : ResumeWhenIdleAsync(cancelling, _refreshGeneration);
    }
    private async Task ResumeWhenIdleAsync(Task cancelling, long generation)
    {
        // Unlock can have started another operation while the provider was still blocked.
        // Await its cancellation so explicit resume also waits for the new snapshot.
        await cancelling;
        if (generation == _refreshGeneration) await RefreshAutomaticallyAsync(force: true);
    }
    public Task ResumeAfterSystemPauseAsync() => _refreshPause == RefreshPause.User
        ? Task.CompletedTask : ResumeAutomaticRefreshAsync(force: true);
    private Task ReloadWhileStoppedAsync() => RunAsync(token => ReloadAsync(token), automatic: true);
    private void ResumeFileMonitoring()
    {
        _refreshPause = RefreshPause.None;
        if (!Locked) _watcher.Replace(Materials.Values.Select(s => s.Source?.Path).OfType<string>(), background: true);
    }
    private Task RefreshAsync(bool automatic)
    {
        if (Locked) return Task.CompletedTask;
        if (!automatic) { _refreshPause = RefreshPause.None; RefreshPersonalEvents(force: true); }
        if (Busy) { _pendingRefresh = true; return Task.CompletedTask; }
        var incomplete = false;
        var saveFailed = false;
        var epoch = PrivateEpoch;
        async Task ReadFiles(CancellationToken token)
        {
            if (!PreferencesReady) await LoadPreferencesAsync(token);
            InitializePlatform();
            incomplete = !PreferencesReady;
            try
            {
                await _school.BeginAsync(token);
                if (!PreferencesReady) return;
                var kinds = Enum.GetValues<MaterialKind>();
                if (AnalysisYear is null) { incomplete = true; kinds = kinds.Where(kind => kind != MaterialKind.Changes).ToArray(); }
                var results = await Task.WhenAll(kinds.Select(kind => RefreshFileAsync(kind, token)));
                token.ThrowIfCancellationRequested();
                foreach (var result in results)
                {
                    if (result.Error is not null) incomplete = true;
                    saveFailed |= result.SaveFailed;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && epoch != PrivateEpoch)
            { incomplete = true; } // The period changed during unlock. Reload the new lease below.
            catch (Exception error) when (error is not OperationCanceledException && !token.IsCancellationRequested) { incomplete = true; }
        }
        return RunAsync(async token =>
        {
            try
            {
                if (!OfflineTest)
                {
                    await CheckRevisionsAsync(token, force: !automatic);
                    incomplete |= RevisionFailures.Count > 0;
                }
            }
            // Public events do not depend on the school data. ReloadAsync reports the failure if it persists.
            catch (Exception error) when (error is not OperationCanceledException && !token.IsCancellationRequested) { incomplete = true; }
            if (!OfflineTest)
            {
                incomplete |= await CheckSavedEventsAsync(token);
                await CheckCountdownSourcesAsync(token);
            }
            await ReloadAsync(token);
            if (saveFailed) Status = Tr("解析結果を保存できません。");
            else if (!automatic) Status = incomplete
                ? Tr("一部の資料や更新情報を確認できませんでした。各項目の状態を確認してください。保存済みの正常なデータは保持しています。")
                : Tr("資料と更新情報を確認しました。");
        }, Tr("資料と更新情報を確認しています。"), automatic, prepare: ReadFiles);
    }
    private void SetEventUpdateFailure(int year, bool failed)
    {
        if (failed) _failedEventUpdateYears.Add(year); else _failedEventUpdateYears.Remove(year);
        EventsUpdateMessage = UpdateWarning(_failedEventUpdateYears);
    }
    public string? EventsUpdateFor(int? year) => year is { } selected && _failedEventUpdateYears.Contains(selected) ? UpdateWarning([selected]) : null;
    private static string? UpdateWarning(IEnumerable<int> years)
    {
        var failed = years.Order().ToArray();
        return failed.Length == 0 ? null :
            Trf($"{string.Join(Tr("、"), failed)}年度の学校行事を更新確認できませんでした。保存済みの結果を表示しています。");
    }
    public IEnumerable<string> ScheduleEventWarnings(IEnumerable<int> years)
    {
        var relevant = years.Distinct().Order().ToArray();
        foreach (var year in relevant)
            if (EventsSource(year)?.Warning is { } warning) yield return Trf($"{year}年度：{warning}");
        if (UpdateWarning(relevant.Where(_failedEventUpdateYears.Contains)) is { } update) yield return update;
        if (_eventDirectoryFailed) yield return Tr("保存した学校行事を読み込めませんでした。");
        var unread = relevant.Where(_eventReadFailures.Contains).ToArray();
        if (unread.Length > 0) yield return Trf($"{string.Join(Tr("、"), unread)}年度の学校行事を読み込めず、時間割に反映していません。");
    }

    /// <summary>Downloads one saved year again if it changed. Returns false when it could not be checked; the saved year stays usable.</summary>
    private async Task<bool> UpdateEventsAsync(int year, CancellationToken token)
    {
        try
        {
            await _events.SaveAsync(await _api.DownloadEventsAsync(year, await LoadEventsAsync(year, token), token), token);
            SetEventUpdateFailure(year, false); return true;
        }
        catch (ApiException) { SetEventUpdateFailure(year, true); return false; }
    }
    internal async Task<bool> CheckSavedEventsAsync(CancellationToken token = default)
    {
        foreach (var year in AvailableEventYears(token).Where(ChecksEventsAutomatically))
        {
            await UpdateEventsAsync(year, token);
        }
        return _failedEventUpdateYears.Count > 0 || _eventDirectoryFailed;
    }

    public (long Epoch, SchoolDataPeriod Period) SelectionContext => (PrivateEpoch, SchoolDataPeriod.FromInstant(_clock.GetUtcNow()));
    private string MaterialError(MaterialKind kind, string error)
    {
        var item = Materials.GetValueOrDefault(kind);
        if (kind == MaterialKind.Changes || item?.ParseAttempt?.Failure is not { } code) return MaterialSnapshot.ParseReason(error);
        return error == code || error == new PdfParseException(code, item.ParseAttempt.Page, item.ParseAttempt.Cell).Message
            ? MaterialSnapshot.ParseReason(code) : Tr(error);
    }
    public async Task SelectAsync(MaterialKind kind, string path, (long Epoch, SchoolDataPeriod Period)? opened = null)
    {
        var context = opened ?? SelectionContext;
        if (context != SelectionContext || Locked) return;
        var selection = new TaskCompletionSource<MaterialResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _selections[kind] = selection;
        MaterialResult? result = null;
        try
        {
            await RunAsync(async token =>
            {
                await ReloadAsync(token);
                Status = result!.Error is { } failed ? MaterialError(kind, failed) : (result.Parsed ? Tr("資料の解析結果を保存しました。") : Tr("資料を保存しました。"));
            }, prepare: async token =>
            {
                ResumeFileMonitoring();
                if (context != SelectionContext) throw new OperationCanceledException();
                try { result = await TrackMaterialAsync(kind, step => _materials.SelectAsync(kind, path, ParserYearFor(kind), token, step)); }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    // RunAsync reports the storage error. Checks waiting for this request also need its outcome.
                    result = new(kind, false, false);
                    throw;
                }
            });
        }
        finally
        {
            if (_selections.GetValueOrDefault(kind) == selection) _selections.Remove(kind);
            selection.TrySetResult(result);
        }
    }
    /// <summary>Removes one optional material with its results. The file itself is not touched.</summary>
    public Task RemoveMaterialAsync(MaterialKind kind) => RunAsync(async token =>
    {
        await ReloadAsync(token);
        Status = Trf($"{MaterialLabel(kind)}の選択を解除しました。");
    }, prepare: token =>
    {
        _lastFileRuns.Remove(kind);
        _singleFileChecks.Remove(kind);
        return _materials.RemoveAsync(kind, token);
    });
    public Task ReparseAsync(MaterialKind kind)
    {
        MaterialResult? result = null;
        return RunAsync(async token =>
        {
            await ReloadAsync(token);
            Status = result!.Error is { } failed ? MaterialError(kind, failed) : Tr("保存した資料を再解析しました。");
        }, prepare: async token =>
        {
            ResumeFileMonitoring();
            result = await TrackMaterialAsync(kind, step => _materials.ReparseAsync(kind, ParserYearFor(kind), token, step));
        });
    }
    private bool _fetchingSyllabus;
    public bool FetchingLinks { get; private set; }
    public bool OutsideSchool => _revisionChecks.OutsideSchool == true;
    public Task UpdateTimesAsync() => RunAsync(async token =>
    {
        _timesBusy = true;
        try
        {
            StatusChanged?.Invoke();
            await DownloadTimesAsync(token);
        }
        finally { _timesBusy = false; }
    }, Tr("更新情報を確認しています。"));
    private async Task DownloadTimesAsync(CancellationToken token)
    {
        SharedUpdateResults = []; SharedUpdateMessage = null;
        InitializePlatform();
        if (!OfflineTest && !_protocolRegistered)
        { SharedUpdateMessage = PlatformMessage; Status = PlatformMessage!; return; }
        IReadOnlyList<UpdateResult> results;
        try { results = await _shared.UpdateAsync(_authentication.AuthenticateAsync, token); }
        catch (ApiException error) { SharedUpdateMessage = error.Message; throw; }
        catch (OperationCanceledException) { SharedUpdateMessage = Key("取得を中止しました。"); throw; }
        finally { if (!Locked) await ReloadAsync(CancellationToken.None); }
        SharedUpdateResults = results;
        OperationStatus = Tr("取得結果を確認しています。");
        ApplyRevisionCheck(await _shared.RefreshAsync([DataSet.Times], true, token), afterDownload: true);
        _adopted.UnionWith(results.Where(result => result.Updated).Select(result => result.Kind));
        Status = string.Join(" / ", results.Select(r => Trf($"{DataSetTitle(r.Kind)}：{(r.Updated ? Tr("更新しました") : r.Failure is { } failure ? Tr(new ApiException(failure).Message) : Tr("保持しています"))}")));
    }
    /// <summary>When the saved version was last compared successfully with the distributed one.</summary>
    public DateTimeOffset? RevisionCheckedAt(DataSet kind) => _revisionTimes.TryGetValue(kind, out var at) ? at : null;
    private Dictionary<DataSet, DateTimeOffset> _revisionTimes = [];
    /// <summary>After a start or an unlock, the results of the last check stand until the next one.</summary>
    private void RestoreRevisionChecks(IReadOnlyList<SavedRevisionCheck> saved)
    {
        _revisionTimes = saved.Where(check => check.CheckedAt is not null).ToDictionary(check => check.Kind, check => check.CheckedAt!.Value);
        var missing = saved.Where(check => !Revisions.ContainsKey(check.Kind) && !_revisionChecks.Failures.ContainsKey(check.Kind) && !(OutsideSchool && check.Kind == DataSet.Campus)).ToArray();
        if (missing.Length > 0) _revisionChecks = new(
            Revisions.Concat(missing.Where(check => check.Latest is not null).Select(check => KeyValuePair.Create(check.Kind, new RevisionResult(check.Latest!, check.Latest != check.Installed)))).ToDictionary(),
            _revisionChecks.Failures.Concat(missing.Where(check => check.Failure is not null).Select(check => KeyValuePair.Create(check.Kind, check.Failure!.Value))).ToDictionary(), _revisionChecks.OutsideSchool);
    }
    public IReadOnlyList<UpdateResult> SharedUpdateResults { get; private set; } = [];
    public string? SharedUpdateMessage { get => Shown(field); private set; }
    private void ApplyRevisionCheck(RevisionCheckResult check, bool afterDownload = false)
    {
        _revisionChecks = _revisionChecks.Merge(check);
        if (afterDownload)
        {
            foreach (var kind in check.Revisions.Keys) _revisionTimes[kind] = _clock.GetUtcNow();
            return;
        }
        _adopted.ExceptWith(check.Revisions.Keys);
        _adopted.UnionWith(check.Revisions.Where(pair => pair.Value.Downloaded).Select(pair => pair.Key));
        // A public check cannot clear an authentication error. Only the next download resets that message.
        SharedUpdateResults = SharedUpdateResults.Where(result => result.Failure is null || !check.Revisions.ContainsKey(result.Kind)).ToArray();
    }
    private Task? _linksRevisionTask;
    private bool _checkingSyllabusWithLinks;
    private long _linksRevisionEpoch, _linksRevisionGeneration;
    public Task CheckLinkRevisionAsync(bool force = false, bool includeSyllabus = false)
    {
        if (!ChecksPublicData) return Task.CompletedTask;
        if (_linksRevisionTask is not null && _linksRevisionEpoch == PrivateEpoch && _linksRevisionGeneration == _operationGeneration)
            return includeSyllabus && !_checkingSyllabusWithLinks
                ? Task.WhenAll(_linksRevisionTask, RefreshFeedsAsync([DataSet.Syllabus], force)) : _linksRevisionTask;
        DataSet[] kinds = includeSyllabus ? [DataSet.Links, DataSet.Campus, DataSet.Syllabus] : [DataSet.Links, DataSet.Campus];
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _checkingSyllabusWithLinks = includeSyllabus;
        _linksRevisionTask = completion.Task;
        _linksRevisionEpoch = PrivateEpoch; _linksRevisionGeneration = _operationGeneration;
        _ = Check();
        return completion.Task;
        async Task Check()
        {
            try
            {
                await RefreshFeedsAsync(kinds, force);
            }
            finally
            {
                if (ReferenceEquals(_linksRevisionTask, completion.Task)) _linksRevisionTask = null;
                completion.TrySetResult();
            }
        }
    }
    public Task RefreshSyllabusAsync() => RefreshFeedsAsync([DataSet.Syllabus], true);

    private Task RefreshFeedsAsync(DataSet[] kinds, bool force) => RunAsync(async token =>
    {
        FetchingLinks = kinds.Contains(DataSet.Links);
        _fetchingSyllabus = kinds.Contains(DataSet.Syllabus);
        try
        {
            StatusChanged?.Invoke();
            await RefreshSharedAsync(kinds, force, token);
            await ReloadAsync(token);
        }
        finally { FetchingLinks = _fetchingSyllabus = false; }
    }, Tr("更新情報を確認しています。"), automatic: true,
        skipIf: force ? null : async token => await _shared.FreshAsync(kinds, token) && (!kinds.Contains(DataSet.Syllabus) || _departmentSyllabus.Fresh(CurrentSyllabusScope)));

    public Task FetchEventsAsync(int year) => RunAsync(async token =>
    {
        _eventsFetching = year;
        try
        {
            StatusChanged?.Invoke();
            await _events.SaveAsync(await _api.DownloadEventsAsync(year, await LoadEventsAsync(year, token), token), token);
            SetEventUpdateFailure(year, false);
        }
        catch (ApiException) { SetEventUpdateFailure(year, true); _ = CheckEventSourceAsync(year, force: true); throw; }
        finally { _eventsFetching = null; }
        await ReloadAsync(token, updatedYear: year);
        Status = Tr("学校行事を保存しました。");
    });
    public string? PlatformPreferenceMessage { get => Shown(field); private set; }
    internal Task SavePlatformPreferencesAsync(Func<UserPreferences, UserPreferences> update,
        Func<UserPreferences, Task> applyPlatform) => SavePreferencesWithResultAsync(update, applyPlatform);
    public Task SavePreferencesAsync(Func<UserPreferences, UserPreferences> update) => SavePreferencesWithResultAsync(update);
    internal async Task<bool> SavePreferencesWithResultAsync(Func<UserPreferences, UserPreferences> update,
        Func<UserPreferences, Task>? applyPlatform = null)
    {
        await _preferenceOperations.WaitAsync();
        try
        {
            if (!PreferencesReady) { Status = Tr("個人設定を読み込めませんでした。再読み込みしてください。"); return false; }
            var previous = Preferences;
            var next = update(previous).ValidatedChange(previous);
            var saving = false;
            try
            {
                if (applyPlatform is not null) await applyPlatform(next);
                saving = true;
                await _preferences.SaveAsync(next);
            }
            catch
            {
                if (applyPlatform is not null)
                {
                    try
                    {
                        await applyPlatform(previous);
                        PlatformPreferenceMessage = saving ? Key("個人設定を保存できなかったため、Windowsの設定を元に戻しました。")
                            : Key("Windowsの設定を変更できませんでした。以前の設定を維持しています。");
                    }
                    catch { PlatformPreferenceMessage = Key("Windowsの設定を元に戻せませんでした。自動起動・常駐の実際の状態をWindows側で確認してください。"); }
                }
                Status = PlatformPreferenceMessage ?? Tr("個人設定を保存できませんでした。もう一度お試しください。");
                return false;
            }
            Preferences = next;
            if (next.Language != previous.Language) { DisplayLanguage.Apply(next.Language); DismissStatus(); }
            if (applyPlatform is not null) PlatformPreferenceMessage = null;
            // The preference check below also handles recovery after enabling notices.
            var enabled = (!previous.NotifyChanges && next.NotifyChanges) || (!previous.NotifySpecials && next.NotifySpecials);
            var recovered = enabled && RetryRegistration(userRequested: true);
            if (!Locked && _displayPeriod is not null && !_statusLifetime.IsCancellationRequested)
                try { await CheckNotificationsAsync(recovered ? OperationToken() : _session.Token); }
                catch (OperationCanceledException) { }
                catch { Status = Tr("設定は保存しましたが、通知の確認を完了できませんでした。"); }
            FollowSyllabusScope(previous);
            return true;
        }
        catch { Status = Tr("個人設定を保存できませんでした。もう一度お試しください。"); return false; }
        finally
        {
            await ClearExpiredNotificationsAsync();
            _preferenceOperations.Release(); RefreshCountdown(); SnapshotChanged?.Invoke();
        }
    }
    public async Task<byte[]> ReadPdfAsync(MaterialKind kind, bool accepted)
    {
        if (Locked) throw new OperationCanceledException();
        var lease = await _school.BeginAsync();
        var source = accepted ? Materials.GetValueOrDefault(kind)?.Analysis?.OriginalId : Materials.GetValueOrDefault(kind)?.Source?.Id;
        return source is not null ? await _school.ReadOriginalAsync(lease, source) : throw new InvalidDataException("保存したPDFがありません。");
    }
    public Task<ChangeEditorSession> OpenChangeEditorAsync(string? sheet = null, int? headerRow = null) =>
        Locked ? Task.FromCanceled<ChangeEditorSession>(new(true)) : _materials.OpenChangeEditorAsync(ParserYear, sheet, headerRow, OperationToken());
    /// <returns>Why nothing was saved, or null.</returns>
    public async Task<string?> SaveChangeEditsAsync(ChangeEditorSession session, ChangeWorkbookReview view, IReadOnlyDictionary<int, ChangeRowEdit> edits)
    {
        var saved = false; string? failure = null;
        await RunAsync(async token =>
        {
            await ReloadAsync(token);
            Status = failure ?? Tr("個人修正を時間割に反映しました。");
        }, prepare: async token =>
        {
            using var waiting = await WaitForOfflineWriteAsync();
            try { await _materials.SaveChangeEditsAsync(session, view, edits, ParserYear, token); saved = true; }
            catch (Exception error) when (error is ChangeParseException || error is InvalidDataException && !_school.Damaged) { failure = Tr(error.Message); }
        });
        return saved ? null : failure ?? Status;
    }
    public SavedLinks? CampusRecord { get; private set; }
    public SavedLinks? LinksRecord { get; private set; }
    private string _namesRevision = "";
    public SavedTimes? TimesRecord { get; private set; }
    public SavedSyllabus? SyllabusRecord { get; private set; }
    private readonly SortedSet<int> _eventReadFailures = [];
    private bool _eventDirectoryFailed;
    public string? EventStorageMessage => StorageWarning(_eventReadFailures);
    private string? StorageWarning(IReadOnlyCollection<int> failures)
    {
        var messages = new List<string>();
        if (_eventDirectoryFailed) messages.Add(Tr("保存した学校行事のフォルダーを読み込めませんでした。行事を再確認してください。他の資料は引き続き表示します。"));
        if (failures.Count > 0) messages.Add(Trf($"{string.Join(Tr("、"), failures)}年度の保存した学校行事を読み込めませんでした。この年度の行事は時間割に反映していません。設定の「学校行事」で取得し直してください。他の資料は引き続き表示します。"));
        return messages.Count == 0 ? null : string.Join(" ", messages);
    }
    private IReadOnlyList<int> AvailableEventYears(CancellationToken token)
    {
        var read = _events.LoadSavedYearsAvailable(token);
        _eventDirectoryFailed = read.Failed;
        if (!read.Failed) _eventReadFailures.IntersectWith(read.Years);
        return read.Years;
    }
    private async Task<SavedEvents?> LoadEventsAsync(int year, CancellationToken token)
    {
        var read = await _events.LoadAvailableAsync(year, token);
        if (read.Failed) _eventReadFailures.Add(year); else _eventReadFailures.Remove(year);
        return read.Events;
    }
    private async Task ReloadSchoolAsync(CancellationToken token, int? updatedYear)
    {
        var lease = await _school.BeginAsync(token);
        // An empty in-memory snapshot also occurs on same-period startup and
        // unlock. Only the store's actual retention reset invalidates OS tags.
        await ClearExpiredNotificationsAsync();
        RetentionRecoveryNeeded = false;
        var snapshots = new Dictionary<MaterialKind, MaterialSnapshot>();
        foreach (var kind in Enum.GetValues<MaterialKind>()) snapshots[kind] = await LoadMaterialAsync(lease, kind, token);
        await _shared.RemoveObsoleteNamesAsync(lease, token);
        var linksRecord = await _shared.LoadLinksAsync(lease, DataSet.Links, token);
        var campusRecord = await _shared.LoadLinksAsync(lease, DataSet.Campus, token);
        var links = LinksPayload.Merge(linksRecord?.Payload, campusRecord?.Payload);
        var timesRecord = await _shared.LoadTimesAsync(lease, token); var times = timesRecord?.Data;
        var syllabusRecord = await _shared.LoadSyllabusAsync(lease, token);
        await _departmentSyllabus.LoadAsync(lease, token);
        var damaged = new HashSet<DataSet>();
        foreach (var (kind, missing) in new[] { (DataSet.Links, linksRecord is null), (DataSet.Campus, campusRecord is null), (DataSet.Times, timesRecord is null), (DataSet.Syllabus, syllabusRecord is null) })
            if (missing && await _shared.IsDamagedAsync(kind, lease, token)) damaged.Add(kind);
        var revisionChecks = await _shared.LoadChecksAsync(lease, token);
        var (eventRecords, events) = await LoadPublicEventsAsync(token);
        await LoadCountdownEventsAsync(eventRecords, token);
        await _countdownEdits.WaitAsync(token);
        try { await LoadClassOriginsAsync(lease, token); }
        finally { _countdownEdits.Release(); }
        token.ThrowIfCancellationRequested();
        if (await _school.BeginAsync(token) != lease) throw new OperationCanceledException();
        var timetable = snapshots[MaterialKind.Timetable].Analysis?.Timetable;
        var data = new ScheduleData(timetable, snapshots[MaterialKind.Changes].Analysis?.ScheduleChanges,
            new[] { snapshots[MaterialKind.Exam].Analysis?.Special, snapshots[MaterialKind.ExamReturn].Analysis?.Special }.OfType<SpecialAnalysis>().ToArray(), events, times,
            snapshots[MaterialKind.Changes].Analysis?.UnresolvedChanges, snapshots[MaterialKind.Changes].Analysis?.PersonalNotice);
        var fallbackYear = Today.SchoolYear();
        var names = await Task.Run(() =>
        {
            MappingRules rules;
            try { rules = SchoolNames.Build(data, syllabusRecord?.Data, fallbackYear, token); }
            catch (InvalidDataException) { return (Rules: (MappingRules?)null, Revision: "", Visibility: "no-mapping"); }
            return (Rules: (MappingRules?)rules, Revision: NotificationDiff.Digest(DataCodec.Encode(rules)),
                Visibility: NotificationDiff.Digest(DataCodec.Encode(rules.Subjects.Where(r => r.InternationalStudent == true).ToArray())));
        }, token);
        if (await _school.BeginAsync(token) != lease) throw new OperationCanceledException();
        Mappings = names.Rules; MappingRevision = names.Visibility; _namesRevision = names.Revision;
        LinksRecord = linksRecord; CampusRecord = campusRecord; TimesRecord = timesRecord; SyllabusRecord = syllabusRecord; DamagedData = damaged;
        RestoreRevisionChecks(revisionChecks);
        Materials = snapshots; Links = links; SavedEventYears = eventRecords.Keys.Order().ToArray(); EventRecords = eventRecords; PruneEventSourceChecks();
        Data = data;
        RetentionReadFailed = false;
        if (_lastLoadedPeriod is { } previousPeriod && previousPeriod != lease.Period) PeriodChangedNotice = true;
        if (_lastLoadedPeriod is null)
            _notifications.RememberLocalFiles(snapshots.Where(p => p.Value.Source is not null)
                .ToDictionary(p => p.Key, p => p.Value.Source!.Digest));
        _lastLoadedPeriod = _displayPeriod = lease.Period;
        UpdateNavigationPeriod();
        _retentionRetry = null;
        if (_refreshPause == RefreshPause.Retention) _refreshPause = RefreshPause.None;
        try { await _school.CollectOriginalsAsync(lease, token); }
        catch (Exception error) when (error is not OperationCanceledException) { /* Unused originals can be removed at the next start. */ }
        if (!AutomaticRefreshPaused && !_session.IsCancellationRequested) _watcher.Replace(snapshots.Values.Select(s => s.Source?.Path).OfType<string>(), background: true);
        RefreshCountdown();
        ShowRequestedNotice();
        try { await CheckNotificationsAsync(token); }
        catch (Exception error) when (error is not OperationCanceledException) { /* NotificationStatus tells it. The data itself is ready. */ }
        SnapshotChanged?.Invoke();
        if (!_session.IsCancellationRequested) foreach (var year in EventRecords.Keys) _ = CheckEventSourceAsync(year, force: year == updatedYear);
    }
    private async Task CheckNotificationsAsync(CancellationToken token)
    {
        // Without the settings nobody knows which notices are wanted, so the pending ones stay as they are.
        if (!PreferencesReady) return;
        if (Volatile.Read(ref _notificationReset) != Volatile.Read(ref _clearedNotificationReset))
        {
            _notificationCheckFailed = true;
            return;
        }
        var eligible = Materials.Where(p => HasCurrentAnalysis(p.Key)).ToDictionary(p => p.Key, p => p.Value.Analysis!.SourceDigest);
        var availability = new[] { MaterialKind.Changes, MaterialKind.Exam, MaterialKind.ExamReturn }.ToDictionary(
            kind => kind == MaterialKind.Changes ? "changes" : kind == MaterialKind.Exam ? "exam" : "examReturn",
            kind => Materials[kind] is { Source: null, Damaged: false } ? NotificationSourceState.Absent
                : eligible.ContainsKey(kind) ? NotificationSourceState.Available : NotificationSourceState.Unavailable);
        var failed = Materials.Where(p => !p.Value.Damaged && p.Value.Source is { } source
            && p.Value.ParseAttempt is { Parsing: true, Failure.Length: > 0 } attempt
            && attempt.SourceDigest == source.Digest && attempt.ParserVersion == MaterialCoordinator.ParserVersion(p.Key)
            && (p.Key != MaterialKind.Changes || attempt.SchoolYear == AnalysisYear
                && attempt.ChangeError is not (ChangeErrorCode.Cancelled or ChangeErrorCode.Storage)))
            .ToDictionary(p => p.Key, p => p.Value.Source!.Digest);
        _notificationCheckFailed = true;
        await _notifications.CheckAsync(eligible.ContainsKey(MaterialKind.Changes) ? Data : Data with { Changes = null, PendingChanges = null, PersonalChanges = null }, eligible, Preferences, Today, token, availability,
            Mappings is { } rules ? change => TimetableEngine.IsInternationalChange(change, rules.IsInternationalChangeField) : null, MappingRevision, registered: _notificationSink.IsRegistered, failedDigests: failed);
        _notificationCheckFailed = false;
    }
    // A late removal must finish before new notices are sent. Never block opening the next term on Windows.
    private async Task ClearExpiredNotificationsAsync()
    {
        var reset = Volatile.Read(ref _notificationReset);
        if (reset == Volatile.Read(ref _clearedNotificationReset)) return;
        Task cleanup;
        lock (_notificationResets)
        {
            if (!_resetWork.IsCompleted) return;
            if (reset == Volatile.Read(ref _clearedNotificationReset)) return;
            cleanup = _resetWork = ClearBothAsync();
        }
        await Task.WhenAny(cleanup, Task.Delay(TimeSpan.FromSeconds(1)));

        async Task ClearBothAsync()
        {
            try
            {
                var updates = Task.Run(() => _notifications.ClearAsync());
                var exams = ClearCountdownNoticesAsync(privateOnly: true);
                // Countdown removal already serializes with its next plan, which retries any leftovers.
                await updates;
                Volatile.Write(ref _clearedNotificationReset, reset);
                await exams;
            }
            catch { /* Retry on the next refresh. */ }
        }
    }
    private CancellationToken OperationToken()
    {
        if (_session.IsCancellationRequested) { _session.Dispose(); _session = new(); }
        return _session.Token;
    }

    // External providers may stop responding. Only publishing the snapshot needs the common gate.
    private async Task RunAsync(Func<CancellationToken, Task> action, string? progress = null, bool automatic = false,
        Func<CancellationToken, Task<bool>>? skipIf = null, Func<CancellationToken, Task>? prepare = null, CancellationToken stop = default)
    {
        if (Locked) { Status = Tr("Windowsのロック中は学校データを利用できません。"); return; }
        var epoch = PrivateEpoch; var generation = _operationGeneration;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(OperationToken(), stop);
        var token = linked.Token;
        var entered = false; var started = false;
        void Start()
        {
            OperationStatus = progress ?? Tr("処理しています。");
            started = true;
            if (++_activeOperations == 1) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Busy = true;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (prepare is not null) { Start(); await prepare(token); }
            await _operations.WaitAsync(token); entered = true;
            token.ThrowIfCancellationRequested();
            if (Locked || generation != _operationGeneration) throw new OperationCanceledException();
            if (epoch != PrivateEpoch && prepare is null)
            { Status = Tr("学校データの利用状態が変わったため処理を中止しました。もう一度お試しください。"); return; }
            if (skipIf is not null && await skipIf(token)) return;
            if (!started) Start();
            await action(token);
        }
        catch (OperationCanceledException)
        {
            if (!stop.IsCancellationRequested) Status = Tr("処理を中止しました。保存期間内の正常なデータは保持しています。");
        }
        catch (SchoolDataStore.RetentionStateException error)
        {
            RetentionRecoveryNeeded = error.CanRecover; Status = Tr(error.Message);
        }
        catch (ApiException error) { Status = Tr(error.Message); }
        catch (SourceException error) { Status = Tr(error.Message); }
        catch when (_school.Damaged) { Status = Tr("保存した学校データが破損しています。画面上部の案内から復旧できます。"); }
        catch { Status = Tr("処理を完了できませんでした。保存済みの正常なデータは保持しています。もう一度お試しください。"); }
        finally
        {
            // Retention can cancel the operation before ReloadAsync is reached.
            // Its obsolete OS history must still be removed after cancellation.
            await ClearExpiredNotificationsAsync();
            if (entered) _operations.Release();
            if (started)
            {
                if (--_activeOperations == 0)
                {
                    var idle = _idle; _idle = null; Busy = false; idle?.TrySetResult();
                }
                SnapshotChanged?.Invoke();
            }
            if (!automatic && Status.Length > 0) _statusUntil = _clock.GetUtcNow().AddSeconds(5);
            if (!Busy && _pendingRefresh)
            {
                _pendingRefresh = false;
                var refresh = _refreshGeneration;
                _dispatcher.TryEnqueue(() => { if (refresh == _refreshGeneration) _ = RefreshAutomaticallyAsync(force: true); });
            }
        }
    }
    public Task RecoverRetentionAsync() => RunAsync(async token =>
    {
        if (!RetentionRecoveryNeeded) return;
        await _school.RecoverRetentionAsync(token);
        RetentionRecoveryNeeded = false;
        // Retention invalidates the old session while resetting the store.
        // Load through a new operation rather than applying its cancelled lease.
        ResumeAfterReset();
        Status = Tr("学校データを初期化しました。資料を選び直し、学校アカウントのデータを再取得してください。");
    });

    private void ResumeAfterReset()
    {
        if (_refreshPause == RefreshPause.User) _dispatcher.TryEnqueue(() => _ = ReloadWhileStoppedAsync());
        else { _refreshPause = RefreshPause.None; _pendingRefresh = true; }
    }

    private void DiscardPendingRefresh()
    {
        _watcher.CancelPending(); Interlocked.Increment(ref _refreshGeneration); _pendingRefresh = false;
    }

    public void Cancel()
    {
        if (_refreshPause == RefreshPause.None) _refreshPause = RefreshPause.Temporary;
        _shared.InvalidateChecks(); _departmentSyllabus.InvalidateChecks(); CancelEventSourceChecks(); _sourceBudgets.Clear();
        _operationGeneration++; DiscardPendingRefresh(); _watcher.Replace([], background: true); _session.Cancel(); _authentication.Cancel();
    }
    public void SuspendAutomaticRefresh()
    {
        _refreshPause = RefreshPause.User;
        Cancel();
        Status = Busy ? Tr("中止を要求しました。処理の終了を待っています。") : Tr("自動確認を一時停止しました。");
        SnapshotChanged?.Invoke();
    }
    public async Task SetLockedAsync(bool locked)
    {
        Locked = locked; Cancel(); if (locked) ClearPersonalEvents(); ClearPrivateData(retention: false);
        await _school.SetProtectedDataAvailableAsync(!locked);
        if (locked || Locked) return;
        await LoadPersonalEventsAsync(CancellationToken.None);
        // Restore the local snapshot for viewing and manual checks without polling the selected paths.
        if (_refreshPause == RefreshPause.User) await ReloadWhileStoppedAsync();
        else if (Enum.GetValues<MaterialKind>().Any(ReadingFile)) _ = ResumeAfterSystemPauseAsync();
        else await ResumeAfterSystemPauseAsync();
    }
    public static string MaterialLabel(MaterialKind kind) => FileCheckRun.Title(kind);
    public async ValueTask DisposeAsync()
    {
        var sourceTasks = _sourceChecks.Values.Concat(_sourceFollowUps.Values).Select(v => v.Task).ToArray();
        _statusLifetime.Cancel(); Cancel(); _personalSession.Cancel(); _timer.Stop(); _watcher.Dispose(); _authentication.Dispose();
        await Task.WhenAll(sourceTasks); await _servicesRefresh; await NotificationRecovery; await _departmentRefresh;
        if (_idle is { } idle) await idle.Task;
        await _operations.WaitAsync(); await _preferenceOperations.WaitAsync(); await _countdownEdits.WaitAsync();
        await Task.WhenAny(Task.WhenAll(_countdownWork, _resetWork), Task.Delay(TimeSpan.FromSeconds(1)));
        await _personalRefresh; await _personalEdits.WaitAsync();
        await _school.DisposeAsync(); _notificationSink.Dispose(); _http.Dispose(); _session.Dispose(); _operations.Dispose(); _preferenceOperations.Dispose(); _countdownEdits.Dispose();
        if (_resetWork.IsCompleted && _countdownWork.IsCompleted) _countdownNotices.Dispose();
    }
}
