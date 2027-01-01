using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Takupoke.Infrastructure.Materials;

namespace Takupoke.Win.ViewModels;

/// <summary>The answer of one 「更新状況を確認」: a first sentence and one line per kind of data that has something to tell.</summary>
public sealed record StatusCheckResult(string Headline, StatusTone Tone, IReadOnlyList<string> Details, DateTimeOffset FinishedAt);

public sealed partial class AppViewModel
{
    public static IReadOnlyList<(PublicService Service, string Title, (string Id, string Title)[] Features)> StatusServices =>
    [
        (PublicService.Api, Tr("たくポケAPI"), [("events", Tr("行事配信")), ("links", Tr("リンク集")), ("timetable-times", Tr("授業時刻"))]),
        (PublicService.Authentication, Tr("たくにん"), [("database", Tr("認証データベース")), ("oidc", Tr("認証設定と署名"))])
    ];
    private static readonly TimeSpan MonitoringLifetime = TimeSpan.FromMinutes(3);
    private readonly PublicStatusClient _statusClient;
    private readonly bool _statusNetwork;
    private readonly CancellationTokenSource _statusLifetime = new();
    private readonly Dictionary<PublicService, FunctionalStatus> _functional = [];
    private readonly HashSet<PublicService> _failedFunctional = [];
    private readonly Dictionary<PublicService, (PublicMonitor Monitor, DateTimeOffset ReceivedAt)> _monitors = [];
    private readonly EventPublisherStatus _publisher = new();
    private readonly HashSet<DataSet> _adopted = [];
    private Task _servicesRefresh = Task.CompletedTask;
    private PublicMonitoringResult? _monitoring;
    private bool _publisherLoaded, _sharedBusy, _timesBusy;
    private int? _eventsFetching;

    /// <summary>Progress and results of checks and the service information. The data itself is reported by SnapshotChanged.</summary>
    public event Action? StatusChanged;

    // MARK: Services

    public bool ServicesChecking => !_servicesRefresh.IsCompleted;
    public bool MonitoringFailed { get; private set; }
    public DateTimeOffset? MonitoringCheckedAt => _monitoring?.ReceivedAt;

    /// <summary>Reads the public service information. A request already running answers later callers too.</summary>
    public Task RefreshServicesAsync()
    {
        if (!_statusNetwork || ServicesChecking || _statusLifetime.IsCancellationRequested) return _servicesRefresh;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _servicesRefresh = completion.Task; StatusChanged?.Invoke();
        _ = Refresh();
        return completion.Task;
        async Task Refresh()
        {
            var token = _statusLifetime.Token;
            try
            {
                await LoadPublisherStatusAsync(token);
                var services = StatusServices.Select(entry => (entry.Service, Result: Read(() => _statusClient.DownloadAsync(entry.Service, token)))).ToArray();
                var monitoring = Read(() => _statusClient.DownloadMonitoringAsync(_monitoring, token));
                foreach (var (service, result) in services)
                    if (await result is { } status)
                    {
                        _functional[service] = status; _failedFunctional.Remove(service);
                        if (service == PublicService.Api) await AcceptPublisherStatusAsync(status, token);
                    }
                    else _failedFunctional.Add(service);
                var latest = await monitoring; MonitoringFailed = latest is null;
                if (latest is not null)
                {
                    _monitoring = latest;
                    foreach (var (service, monitor) in latest.Snapshot.Services) _monitors[service] = (monitor, latest.ReceivedAt);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* The archive is advisory. */ }
            finally { completion.TrySetResult(); if (!token.IsCancellationRequested) StatusChanged?.Invoke(); }
        }
        static async Task<T?> Read<T>(Func<Task<T>> fetch) where T : class
        {
            try { return await fetch(); }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or ApiException
                or System.Text.Json.JsonException or IOException or FormatException or ObjectDisposedException) { return null; }
        }
    }
    private async Task LoadPublisherStatusAsync(CancellationToken token)
    {
        if (_publisherLoaded) return;
        _publisherLoaded = true;
        _publisher.Restore(await _events.LoadPublisherStatusAsync(token));
    }
    private async Task AcceptPublisherStatusAsync(FunctionalStatus status, CancellationToken token)
    {
        var previous = _publisher.Archive;
        _publisher.Accept(status, _clock.GetUtcNow());
        if (_publisher.Archive is { Count: > 0 } archive && !archive.SequenceEqual(previous)) await _events.SavePublisherStatusAsync(archive, token);
    }

    public bool HasCurrentMonitor(PublicService service)
    {
        var now = _clock.GetUtcNow();
        return !MonitoringFailed && _monitoring is { } result && now >= result.ReceivedAt && now - result.ReceivedAt < MonitoringLifetime
            && result.Snapshot.Services.ContainsKey(service);
    }
    /// <summary>The last monitoring result received for a service, which may be older than the current state.</summary>
    public (PublicMonitor Monitor, DateTimeOffset ReceivedAt)? RetainedMonitor(PublicService service) =>
        _monitors.TryGetValue(service, out var value) ? value : null;
    public StatusPresentation ServiceStatus(PublicService service) => HasCurrentMonitor(service)
        ? StatusPresentation.Monitor(_monitoring!.Snapshot.Services[service].State)
        : new(Tr("現在の状況は未確認"), StatusTone.Unknown, _monitors.ContainsKey(service) ? Tr("前回取得した情報を詳細で確認できます。") : null);
    public DateTimeOffset? FeatureCheckedAt(PublicService service, string id) => _functional.GetValueOrDefault(service)?.Find(id)?.CheckedAt;
    public StatusPresentation FeatureStatus(PublicService service, string id)
    {
        var now = _clock.GetUtcNow();
        if (_failedFunctional.Contains(service) || _functional.GetValueOrDefault(service) is not { } status || !status.IsCurrent(now)) return StatusPresentation.Unconfirmed;
        return status.Find(id)?.Current(now) switch
        {
            FunctionalState.Available => new(Tr("利用可能"), StatusTone.Good),
            FunctionalState.Unavailable => new(Tr("利用できません"), StatusTone.Unavailable),
            _ => StatusPresentation.Unconfirmed
        };
    }
    public IReadOnlyList<string> ServiceWarnings => StatusServices.Where(entry => ServiceStatus(entry.Service).NeedsAttention
        || entry.Features.Any(feature => FeatureStatus(entry.Service, feature.Id).NeedsAttention)).Select(entry => entry.Title).ToArray();
    /// <summary>When the shown service information next becomes too old to call current.</summary>
    public DateTimeOffset? NextStatusExpiry
    {
        get
        {
            var now = _clock.GetUtcNow();
            var deadlines = _functional.Values.SelectMany(status => status.Features.Select(feature => feature.ValidUntil)
                .Append(status.ValidUntil).Append(status.Data?.Events?.ValidUntil ?? DateTimeOffset.MinValue))
                .Append(_monitoring?.ReceivedAt + MonitoringLifetime ?? DateTimeOffset.MinValue).Where(date => date > now).ToArray();
            return deadlines.Length == 0 ? null : deadlines.Min();
        }
    }

    // MARK: School events

    /// <summary>The published evidence describes one response format, so it is looked up by the saved one.</summary>
    private string EventsFormat(int year) => EventRecords.GetValueOrDefault(year) is { Payload.IdentifiedEvents: null } ? "v1" : "v2";
    private PublicEventVersion? OnlineEventVersion(int year) => _failedFunctional.Contains(PublicService.Api) ? null
        : _functional.GetValueOrDefault(PublicService.Api)?.Data?.Events?.Find(year, EventsFormat(year), _clock.GetUtcNow());
    /// <summary>The current version, or the last one seen: a check that succeeded stays until something newer replaces it.</summary>
    private PublicEventVersion? RecordedEventVersion(int year) => OnlineEventVersion(year) ?? _publisher.Recorded(year, EventsFormat(year));
    private EventSourcePresentation? DeviceEventSource(int year) => EventRecords.TryGetValue(year, out var saved)
        ? (_sourceObservations.GetValueOrDefault(year) ?? new(null, false)).Present(saved, _sourceChecks.ContainsKey(year), _clock.GetUtcNow()) : null;
    public EventSourcePresentation? EventsSource(int year) => EventRecords.ContainsKey(year)
        ? _publisher.Present(year, EventsFormat(year), OnlineEventVersion(year), DeviceEventSource(year), _clock.GetUtcNow()) : null;
    public bool EventsUpdateWaiting(int year) => EventsSource(year)?.UpdateWaiting == true;
    /// <summary>Only what the user should know while looking at the timetable: a difference, or a long time without a check.</summary>
    public string? EventsWarning
    {
        get
        {
            var warnings = SavedEventYears.Select(year => (Year: year, EventsSource(year)?.Warning)).Where(item => item.Warning is not null)
                .Select(item => Trf($"{item.Year}年度：{item.Warning}")).ToArray();
            return warnings.Length == 0 ? null : string.Join("\n", warnings);
        }
    }
    public bool EventsChecking(int year) => _eventsFetching == year || _sourceChecks.ContainsKey(year);
    private bool EventsReady => (_displayPeriod is not null || _publicEventsOnly) && !_eventDirectoryFailed;
    public StatusPresentation EventsStatus(int year) => EventsSource(year) is { UpdateWaiting: true } waiting
        ? new(Tr("更新待ち"), StatusTone.Attention, waiting.Warning, DataUpdateState.UpdateWaiting)
        : StatusPresentation.SchoolEvents(EventsReady, _eventDirectoryFailed || _failedEventUpdateYears.Contains(year), EventsChecking(year),
            _eventReadFailures.Contains(year), EventRecords.ContainsKey(year), EventsSource(year));
    public DateTimeOffset? EventsReviewedAt(int year) => EventRecords.GetValueOrDefault(year)?.DataVersion is { } version
        && _publisher.Recorded(year, EventsFormat(year)) is { ReviewState: "reviewed", ReviewCheckedAt: { } at } recorded
        && recorded.DataVersion == version && at <= _clock.GetUtcNow() ? at : null;
    private bool EventsReviewed(int year) => EventRecords.GetValueOrDefault(year)?.DataVersion is { } version
        && RecordedEventVersion(year) is { ReviewState: "reviewed", ReviewCheckedAt: { } at } recorded
        && recorded.DataVersion == version && at <= _clock.GetUtcNow();
    public StatusPresentation EventsReview(int year) => EventsReviewed(year) ? new(Tr("確認済み"), StatusTone.Good) : StatusPresentation.Unconfirmed;
    public StatusPresentation EventsRevision(int year)
    {
        if (!EventRecords.TryGetValue(year, out var saved)) return new(Tr("未取得"), StatusTone.Neutral);
        if (saved.DataVersion is not { } version || RecordedEventVersion(year) is not { } published) return StatusPresentation.Unconfirmed;
        if (published.DataVersion == version) return new(Tr("配信版と一致"), StatusTone.Good);
        // An older record that differs only leaves the check unconfirmed; it cannot show that a newer version exists.
        if (OnlineEventVersion(year) is null) return StatusPresentation.Unconfirmed;
        return EventsUpdateWaiting(year) ? new(Tr("保存済み"), StatusTone.Neutral) : new(Tr("更新あり"), StatusTone.Attention);
    }
    private DataUpdateState EventsState(int year)
    {
        if (!EventsReady) return _eventDirectoryFailed ? DataUpdateState.Unavailable : DataUpdateState.Checking;
        if (_eventReadFailures.Contains(year)) return DataUpdateState.Unavailable;
        var failed = _failedEventUpdateYears.Contains(year) || _sourceObservations.GetValueOrDefault(year)?.Failed == true;
        var checking = EventsChecking(year);
        if (!EventRecords.TryGetValue(year, out var saved))
            return checking ? DataUpdateState.Checking : failed ? DataUpdateState.Unavailable : DataUpdateState.Unused;
        var source = EventsSource(year);
        if (source is { UpdateWaiting: true } or { Evidence: EventSourceEvidence.Differs }) return DataUpdateState.UpdateWaiting;
        if (checking || source?.Evidence == EventSourceEvidence.Checking) return DataUpdateState.Checking;
        if (failed) return DataUpdateState.Failed;
        if (saved.DataVersion is not { } version || RecordedEventVersion(year) is not { } published) return DataUpdateState.Unconfirmed;
        if (published.DataVersion != version) return OnlineEventVersion(year) is null ? DataUpdateState.Unconfirmed : DataUpdateState.UpdateAvailable;
        return DeviceEventSource(year) is { Evidence: EventSourceEvidence.Matched, Warning: null } && EventsReviewed(year)
            ? DataUpdateState.Confirmed : DataUpdateState.Unconfirmed;
    }

    // MARK: Distributed data and files

    private static readonly DataSet[] DistributedKinds = [DataSet.Links, DataSet.Campus, DataSet.Syllabus, DataSet.Times];
    public static string DataSetTitle(DataSet kind) => kind switch { DataSet.Links => Tr("リンク一覧"), DataSet.Campus => Tr("学内限定のリンク"), DataSet.Syllabus => Tr("シラバス"), _ => Tr("授業時刻") };
    public bool HasData(DataSet kind) => kind switch { DataSet.Links => LinksRecord is not null, DataSet.Campus => CampusRecord is not null,
        DataSet.Syllabus => SyllabusRecord is not null, _ => TimesRecord is not null };
    public bool HasUpdate(DataSet kind) => SharedState(kind) == DataUpdateState.UpdateAvailable;
    public bool SharedCheckFailed => DistributedKinds.Any(SharedFailed);
    private bool SharedFailed(DataSet kind) => RevisionFailures.ContainsKey(kind) || SharedUpdateResults.Any(result => result.Kind == kind && result.Failure is not null);
    private bool Checking(DataSet kind) => _sharedBusy || kind == DataSet.Times && _timesBusy
        || (kind is DataSet.Links or DataSet.Campus) && FetchingLinks || kind == DataSet.Syllabus && (_fetchingSyllabus || _departmentRequests > 0);
    private DataUpdateState SharedState(DataSet kind) => DamagedData.Contains(kind) && !Checking(kind) ? DataUpdateState.Unavailable : StatusPresentation.Distributed(HasData(kind), Revisions.GetValueOrDefault(kind)?.Changed == true,
        SharedFailed(kind), Checking(kind), Revisions.ContainsKey(kind) ? true : null);
    public StatusPresentation LinksStatus
    {
        get
        {
            var everyone = SharedStatus(DataSet.Links);
            var campus = SharedStatus(DataSet.Campus);
            if (everyone.NeedsAttention) return everyone;
            return campus.NeedsAttention || LinksRecord is null && CampusRecord is not null ? campus : everyone;
        }
    }
    public StatusPresentation SharedStatus(DataSet kind) => DamagedData.Contains(kind) && !Checking(kind)
        ? new(Tr("保存データを読み込めません"), StatusTone.Attention, Tr("保存済みのデータを読み込めませんでした。更新を試してください。"))
        : kind == DataSet.Syllabus && DepartmentSyllabusFailure is not null && !_revisionChecks.Failures.ContainsKey(kind) ? DepartmentSyllabusStatus
        : StatusPresentation.Downloaded(SharedState(kind), HasData(kind), _adopted.Contains(kind));
    private async Task CheckRevisionsAsync(CancellationToken token, bool force)
    {
        _sharedBusy = true; StatusChanged?.Invoke();
        try { await RefreshSharedAsync(DistributedKinds, force, token); }
        finally { _sharedBusy = false; }
    }

    public string? EventsYearText { get; set; }
    public int? StatusYear
    {
        get
        {
            var text = EventsYearText?.Trim() ?? "";
            if (text.Length == 0) return Today.SchoolYear();
            return text.Length == 4 && int.TryParse(text, out var year) && year is >= 1900 and <= 9998 ? year : null;
        }
    }
    private int? AnalysisYear => ChangeNormalizer.EffectiveSchoolYear(Preferences.DefaultSchoolYear, Today);
    private IEnumerable<(string Title, DataUpdateState State)> FileStates()
    {
        if (_displayPeriod is null) return [(Tr("時間割ファイル"), SchoolDataUnavailable ? DataUpdateState.Unavailable : DataUpdateState.Checking)];
        var engine = HomeEngine;
        var missing = Preferences.SelectedClasses.SelectMany(name => engine.MissingDocuments(Today, name)).Select(item => item.Kind).ToHashSet();
        return Enum.GetValues<MaterialKind>().Select(kind => (FileCheckRun.Title(kind), missing.Contains(kind) ? DataUpdateState.Unavailable
            : ReadingFile(kind) || _fileChecks.Keys.Any(run => run.Kinds.Contains(kind) && !run.Finished) ? DataUpdateState.Checking
            : (Materials.GetValueOrDefault(kind) ?? new(null, null, null, null)).Presentation(kind, AnalysisYear).UpdateState!.Value));
    }
    public StatusPresentation FileSummary => StatusPresentation.DataSummary(FileStates().ToArray());
    /// <summary>All the data in use, in one sentence.</summary>
    public StatusPresentation DataSummary => StatusPresentation.DataSummary([(Tr("学校行事"), StatusYear is { } year ? EventsState(year) : DataUpdateState.Unavailable),
        .. DistributedKinds.Select(kind => (DataSetTitle(kind), _displayPeriod is null ? SchoolDataUnavailable ? DataUpdateState.Unavailable : DataUpdateState.Checking : SharedState(kind))), .. FileStates()]);
    public StatusPresentation StorageStatus => RetentionRecoveryNeeded || StorageRecoveryNeeded || PreferencesDamaged ? new(Tr("保存データを利用できません"), StatusTone.Unavailable, Tr("画面上部の案内から復旧できます。"))
        : _schoolReadFailed || PreferencesMessage is not null ? new(Tr("保存データを読み込めません"), StatusTone.Unavailable, Tr("保存先を確認して、もう一度お試しください。保存済みの内容は変更していません。"))
        : _eventDirectoryFailed ? new(Tr("保存データを読み込めません"), StatusTone.Unavailable)
        : _displayPeriod is null || !PreferencesReady ? new(Tr("保存データを確認中"), StatusTone.Checking) : new(Tr("保存先を利用可能"), StatusTone.Good);

    // MARK: File checks

    private sealed record FileRequest(string SelectionId, Task<MaterialResult?>? Replacement, int? Year);
    private readonly Dictionary<FileCheckRun, (CancellationTokenSource Stop, IReadOnlyDictionary<MaterialKind, FileRequest> Requests)> _fileChecks = [];
    private readonly Dictionary<MaterialKind, FileCheckRun> _singleFileChecks = [];
    /// <summary>The files page's own check. The status page's check is separate and never replaces its result.</summary>
    public FileCheckRun? FileCheck { get; private set; }
    public FileCheckRun? SingleFileCheck(MaterialKind kind) => _singleFileChecks.GetValueOrDefault(kind);

    private readonly Dictionary<MaterialKind, FileCheckRun> _lastFileRuns = [];
    // Selection, automatic refresh and reanalysis report the same steps as a manual check.
    // Only the newest request for this kind owns the row. Its result still comes from the saved snapshot.
    private async Task<MaterialResult> TrackMaterialAsync(MaterialKind kind, Func<Action<FileCheckStep>, Task<MaterialResult>> work)
    {
        var run = new FileCheckRun([kind], false, _clock.GetUtcNow());
        _lastFileRuns[kind] = run;
        var outcome = FileCheckOutcome.Failed;
        try
        {
            var result = await work(step => { run.Report(kind, step); StatusChanged?.Invoke(); });
            outcome = result.TimedOut ? FileCheckOutcome.TimedOut : result.Error is not null ? FileCheckOutcome.Failed
                : result.Changed ? FileCheckOutcome.Updated : result.Reanalyzed ? FileCheckOutcome.Reanalyzed : FileCheckOutcome.Unchanged;
            return result;
        }
        catch (OperationCanceledException) { outcome = FileCheckOutcome.Cancelled; throw; }
        finally
        {
            run.Finish(kind, outcome, _clock.GetUtcNow());
            StatusChanged?.Invoke();
        }
    }
    public StatusPresentation MaterialState(MaterialKind kind)
    {
        var item = Materials.GetValueOrDefault(kind);
        if (_lastFileRuns.TryGetValue(kind, out var run))
        {
            switch (run.Outcome(kind))
            {
                case FileCheckOutcome.Pending:
                case FileCheckOutcome.WaitingForPrevious: return new(Tr("待機中"), StatusTone.Checking);
                case FileCheckOutcome.Running: return new(run.StepTitle(kind), StatusTone.Checking);
                case FileCheckOutcome.Failed when run.AwaitingRetry(kind):
                    return new(Tr("再試行待ち"), StatusTone.Attention);
                case FileCheckOutcome.Cancelled when !ReadingFile(kind) && !(item?.AcquisitionAttempt?.At > run.FinishedAt):
                    return new(Tr("前回の処理を中止しました"), StatusTone.Neutral);
            }
        }
        if (ReadingFile(kind)) return new(Trf($"{FileCheckRun.Title(kind)}を取得中"), StatusTone.Checking);
        if (item is null && ScheduleReadFailed) return new(Tr("保存データを読み込めません"), StatusTone.Unavailable);
        return (item ?? new(null, null, null, null)).Presentation(kind, AnalysisYear);
    }
    private FileCheckRun NewFileCheck(IEnumerable<MaterialKind> kinds)
    {
        var requests = kinds.Where(kind => Materials.GetValueOrDefault(kind)?.Source is not null).ToDictionary(kind => kind,
            kind => new FileRequest(Materials[kind].Source!.Id, _selections.GetValueOrDefault(kind)?.Task, AnalysisYear));
        var run = new FileCheckRun(requests.Keys, Busy, _clock.GetUtcNow());
        foreach (var kind in run.Kinds) _lastFileRuns[kind] = run;
        if (!run.Finished) _fileChecks[run] = (new(), requests);
        return run;
    }
    public Task CheckFilesAsync()
    {
        if (Locked || FileCheck is { Finished: false }) return Task.CompletedTask;
        FileCheck = NewFileCheck(Enum.GetValues<MaterialKind>());
        if (FileCheck.Kinds.Count == 0) { ResumeFileMonitoring(); SnapshotChanged?.Invoke(); }
        return CheckFilesAsync(FileCheck);
    }
    public Task CheckFileAsync(MaterialKind kind)
    {
        if (Locked || SingleFileCheck(kind) is { Finished: false }) return Task.CompletedTask;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = CheckFilesAsync(_singleFileChecks[kind] = NewFileCheck([kind]), first);
        return Task.WhenAny(work, first.Task).Unwrap();
    }
    private async Task CheckFilesAsync(FileCheckRun run, TaskCompletionSource? first = null)
    {
        if (run.Finished) return;
        var stop = _fileChecks[run].Stop.Token;
        var generation = _operationGeneration;
        StatusChanged?.Invoke();
        await RunAsync(token => ReloadAsync(token), Tr("時間割ファイルの更新を確認しています。"), automatic: true, prepare: async token =>
        {
            ResumeFileMonitoring();
            await ReadCheckedFilesAsync(run, token, first);
        }, stop: stop);
        EndFileCheck(run, stopped: generation != _operationGeneration);
        StatusChanged?.Invoke();
    }
    /// <summary>A check without an answer for a file ends too: stopped, or not checked when the operation itself failed.</summary>
    private void EndFileCheck(FileCheckRun run, bool stopped)
    {
        if (!_fileChecks.Remove(run, out var check)) return;
        run.FinishRemaining(stopped || check.Stop.IsCancellationRequested ? FileCheckOutcome.Cancelled : FileCheckOutcome.Failed, _clock.GetUtcNow());
        check.Stop.Dispose();
    }
    /// <summary>Stops this check only. A file being read reports its own end; files not started yet are left out at once.</summary>
    public void CancelFileCheck(FileCheckRun run)
    {
        if (!_fileChecks.TryGetValue(run, out var check)) return;
        DiscardPendingRefresh();
        check.Stop.Cancel();
        foreach (var kind in run.Kinds)
            if (run.Outcome(kind) is FileCheckOutcome.Pending or FileCheckOutcome.WaitingForPrevious) run.Finish(kind, FileCheckOutcome.Cancelled, _clock.GetUtcNow());
        StatusChanged?.Invoke();
    }
    private async Task ReadCheckedFilesAsync(FileCheckRun run, CancellationToken token, TaskCompletionSource? first = null)
    {
        if (!_fileChecks.TryGetValue(run, out var check)) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(check.Stop.Token, token);
        var cancel = linked.Token;
        await Task.WhenAll(run.Kinds.Select(Read));
        cancel.ThrowIfCancellationRequested();

        async Task Read(MaterialKind kind)
        {
            var request = check.Requests[kind];
            void Finish(FileCheckOutcome outcome)
            {
                run.Finish(kind, outcome, _clock.GetUtcNow());
                StatusChanged?.Invoke();
            }
            try
            {
                static FileCheckOutcome ReplacementOutcome(MaterialResult? answer) => answer is null ? FileCheckOutcome.Cancelled
                    : answer.TimedOut ? FileCheckOutcome.TimedOut : answer.Parsed ? FileCheckOutcome.Replaced : FileCheckOutcome.Failed;
                if (request.Replacement is { } replacement)
                {
                    Finish(ReplacementOutcome(await replacement.WaitAsync(FileReadTimeout, cancel)));
                    return;
                }
                for (var attempt = 0; ; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (kind == MaterialKind.Changes && (AnalysisYear is null || AnalysisYear != request.Year))
                    { Finish(FileCheckOutcome.Failed); return; }
                    var result = await _materials.CheckAsync(kind, ParserYearFor(kind),
                        step => { run.Report(kind, step); StatusChanged?.Invoke(); }, cancel, request.SelectionId);
                    if (!result.Transient || attempt == FileRetryLimit)
                    {
                        Finish(result.TimedOut ? FileCheckOutcome.TimedOut : result.Replaced ? FileCheckOutcome.Replaced
                            : result.Error is not null ? FileCheckOutcome.Failed : result.Changed ? FileCheckOutcome.Updated
                            : result.Reanalyzed ? FileCheckOutcome.Reanalyzed : FileCheckOutcome.Unchanged);
                        return;
                    }
                    run.AwaitRetry(kind);
                    if (first is not null && !first.Task.IsCompleted)
                    {
                        await RunAsync(inner => ReloadAsync(inner), automatic: true, stop: cancel);
                        first.TrySetResult();
                    }
                    await Task.Delay(FileRetryDelay, cancel);
                    if (_selections.TryGetValue(kind, out var next))
                    {
                        Finish(ReplacementOutcome(await next.Task.WaitAsync(FileReadTimeout, cancel)));
                        return;
                    }
                }
            }
            catch (TimeoutException) { Finish(FileCheckOutcome.TimedOut); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { Finish(FileCheckOutcome.Cancelled); }
        }
    }

    /// <summary>When each file was read and whether it worked. It holds no file names and no content.</summary>
    public string FileReport()
    {
        static string Time(DateTimeOffset? at) => at?.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "-";
        var lines = new List<string> { Tr("ファイル更新の記録（日本時間）") };
        foreach (var kind in Enum.GetValues<MaterialKind>())
        {
            var item = Materials.GetValueOrDefault(kind) ?? new(null, null, null, null);
            lines.Add($"{FileCheckRun.Title(kind)}: {item.AnalysisStatus(kind, AnalysisYear)}");
            lines.Add(Trf($"  取得: {Time(item.AcquisitionAttempt?.At)} {(item.AcquisitionAttempt is null ? "-" : item.AcquisitionAttempt.Failure is null ? Tr("成功") : Tr("失敗"))}"));
            lines.Add(Trf($"  解析: {Time(item.ParseAttempt?.At)} {(item.ParseAttempt is null ? "-" : item.ParseAttempt.Failure is null ? Tr("成功") : Tr("失敗"))} 版{item.ParseAttempt?.ParserVersion}"));
            lines.Add(Trf($"  最終確認成功: {Time(item.Source?.LastCheckedAt)} 最終取得: {Time(item.Source?.AcquiredAt)} 解析結果: {Time(item.Analysis?.ParsedAt)}"));
        }
        return string.Join("\n", lines);
    }

    // MARK: 「更新状況を確認」

    private CancellationTokenSource? _statusCheckStop;
    public bool StatusChecking => _statusCheckStop is not null;
    public bool StatusCheckStopping => _statusCheckStop?.IsCancellationRequested == true;
    /// <summary>The files of the running or latest check.</summary>
    public FileCheckRun? StatusFiles { get; private set; }
    public StatusCheckResult? StatusResult { get; private set; }

    /// <summary>Checks the data in use and the service information in one operation. It never signs in, opens a file picker
    /// or downloads data for the first time. Its progress and result stay after leaving the page.</summary>
    public async Task CheckStatusAsync()
    {
        if (StatusChecking || Locked) return;
        if (_refreshPause == RefreshPause.User) ResumeFileMonitoring();
        var stop = _statusCheckStop = CancellationTokenSource.CreateLinkedTokenSource(OperationToken());
        var files = StatusFiles = NewFileCheck(Enum.GetValues<MaterialKind>());
        var generation = _operationGeneration; var selectedYear = StatusYear; var year = selectedYear.GetValueOrDefault();
        bool completed = false, eventsChecked = false, eventsFailed = false, eventsChecking = false;
        EventSourcePresentation? eventSource = null;
        string[] updates = [], failures = [];
        string? failureStatus = null;
        var services = RefreshServicesAsync();
        StatusChanged?.Invoke();
        try
        {
            await RunAsync(async token =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, token);
                try
                {
                    if (_statusNetwork && !linked.IsCancellationRequested)
                    {
                        await CheckRevisionsAsync(linked.Token, force: true);
                        updates = DistributedKinds.Where(HasUpdate).Select(DataSetTitle).ToArray();
                        failures = DistributedKinds.Where(SharedFailed).Select(DataSetTitle).ToArray();
                    }
                    // Only a year that is already saved; a first download stays an explicit operation.
                    if (_statusNetwork && !linked.IsCancellationRequested && selectedYear.HasValue && EventRecords.ContainsKey(year))
                    {
                        _eventsFetching = year; StatusChanged?.Invoke();
                        eventsFailed = !await UpdateEventsAsync(year, linked.Token); eventsChecked = true;
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested) { }
                finally { _eventsFetching = null; }
                await ReloadAsync(linked.Token);
                if (eventsChecked)
                {
                    await CheckEventSourceAsync(year, force: true).WaitAsync(linked.Token);
                    eventSource = EventsSource(year);
                    eventsChecking = EventsChecking(year);
                }
                completed = true;
            }, Tr("更新状況を確認しています。"), automatic: true, prepare: token => ReadCheckedFilesAsync(files, token), stop: stop.Token);
            // Cancellation may resume the last file inline. Let all stop callbacks finish before allowing another request.
            if (stop.IsCancellationRequested) await Task.Yield();
            if (!completed) failureStatus = Status;
            var stopped = generation != _operationGeneration;
            EndFileCheck(files, stopped);
            try
            {
                if (!stopped) await services.WaitAsync(stop.Token);
            }
            catch (OperationCanceledException) { }
            stopped |= stop.IsCancellationRequested || generation != _operationGeneration;
            var details = new List<string>(); var attention = !completed || files.ResultTone == StatusTone.Attention;
            if (files.ResultMessage is { } message) details.Add(message);
            if (!stopped)
            {
                if (failureStatus is { Length: > 0 }) details.Add(failureStatus);
                if (updates.Length > 0)
                { details.Add(Trf($"{string.Join(Tr("、"), updates)}に更新があります。学校アカウントで更新できます。")); attention = true; }
                if (failures.Length > 0)
                { details.Add(Trf($"{string.Join(Tr("、"), failures)}の更新状況を確認できませんでした。")); attention = true; }
                if (eventsChecked)
                {
                    var source = eventSource;
                    if (eventsFailed || source?.UpdateWaiting == true) attention = true;
                    details.Add(eventsFailed ? Tr("学校行事を確認できませんでした。") : source?.UpdateWaiting == true ? Tr("学校行事は配信元の更新待ちです。")
                        : source?.Evidence == EventSourceEvidence.Checking || eventsChecking ? Tr("学校行事を確認しました。元PDFは配信元で確認中です。") : Tr("学校行事を確認しました。"));
                }
            }
            StatusResult = stopped || files.Kinds.Any(kind => files.Outcome(kind) == FileCheckOutcome.Cancelled)
                ? new(Tr("更新状況の確認を中止しました。"), StatusTone.Neutral, details, _clock.GetUtcNow())
                : attention ? new(Tr("確認が必要なデータがあります。"), StatusTone.Attention, details, _clock.GetUtcNow())
                : new(Tr("確認が完了しました。"), StatusTone.Good, details, _clock.GetUtcNow());
        }
        finally
        {
            EndFileCheck(files, stopped: true);
            _statusCheckStop = null; stop.Dispose(); StatusChanged?.Invoke();
        }
    }
    /// <summary>Stops this check only; other operations are left alone.</summary>
    public void CancelStatusCheck()
    {
        if (_statusCheckStop is not { IsCancellationRequested: false } stop) return;
        DiscardPendingRefresh();
        stop.Cancel();
        if (StatusFiles is { } files) CancelFileCheck(files);
        StatusChanged?.Invoke();
    }
}
