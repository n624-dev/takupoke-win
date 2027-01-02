using Takupoke.Core;
using Takupoke.Win.Platform;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Takupoke.Infrastructure.Recovery;

namespace Takupoke.Win.ViewModels;

/// <summary>Saved data that cannot be read: each part fails on its own, and only the user's confirmation replaces a damaged file.</summary>
public sealed partial class AppViewModel
{
    private bool _notificationCheckFailed;
    /// <summary>The last attempt to load the school data failed. The public events may still be shown.</summary>
    private bool _schoolReadFailed;
    public bool ScheduleReadFailed => _schoolReadFailed;
    public bool EventReadFailed(int year) => _eventDirectoryFailed || _eventReadFailures.Contains(year);
    public Task RetryScheduleReadAsync() => RunAsync(token => ReloadAsync(token));
    private bool _publicEventsOnly;

    /// <summary>The database of the school data or its key is damaged.</summary>
    public bool StorageRecoveryNeeded => _school.Damaged && !Locked;
    private bool SchoolDataUnavailable => RetentionRecoveryNeeded || _schoolReadFailed;
    /// <summary>Distributed data that is saved but cannot be read. It is not the same as data never downloaded.</summary>
    public IReadOnlySet<DataSet> DamagedData
    {
        get => _departmentSyllabus.Damaged ? field.Append(DataSet.Syllabus).ToHashSet() : field;
        private set;
    } = new HashSet<DataSet>();
    /// <summary>The settings file was read, but its content cannot be used.</summary>
    public bool PreferencesDamaged { get; private set; }
    /// <summary>Why the settings are not available; null while they are.</summary>
    public string? PreferencesMessage { get => Shown(field); private set; }

    private async Task LoadPreferencesAsync(CancellationToken token)
    {
        try
        {
            Preferences = await _preferences.LoadAsync(token);
            DisplayLanguage.Apply(Preferences.Language);
            PreferencesReady = true; PreferencesDamaged = false; PreferencesMessage = null;
        }
        catch (PreferencesStore.ReadException error)
        {
            // The defaults are used for display only; nothing is saved over the file.
            PreferencesReady = false; PreferencesDamaged = error.Damaged;
            PreferencesMessage = error.Damaged ? Key("保存した個人設定が破損しているため、設定を利用できません。元のファイルは変更していません。")
                : Key("個人設定を読み込めませんでした。ほかのアプリが使用していないか確認して、もう一度お試しください。元のファイルは変更していません。");
        }
    }
    public Task RetryPreferencesAsync() => RunAsync(async token =>
    {
        if (!PreferencesReady) await LoadPreferencesAsync(token);
        await ReloadAsync(token);
    });
    public async Task ResetPreferencesAsync()
    {
        await _preferenceOperations.WaitAsync();
        try
        {
            if (!PreferencesDamaged) return;
            var reset = await _preferences.PreserveCorruptFileAndResetAsync();
            await LoadPreferencesAsync(CancellationToken.None);
            if (reset && PreferencesReady) Status = Tr("元のファイルを保全して、個人設定を初期化しました。");
        }
        catch (Exception error) when (error is PreferencesStore.ReadException or IOException or UnauthorizedAccessException)
        { Status = Tr("個人設定を初期化できませんでした。元のファイルを保持しています。"); }
        finally { _preferenceOperations.Release(); SnapshotChanged?.Invoke(); }
        if (PreferencesReady && !Locked) await RunAsync(token => ReloadAsync(token), automatic: true);
    }

    public Task RecoverStorageAsync() => RunAsync(async token =>
    {
        if (!StorageRecoveryNeeded) return;
        if (await _school.RecoverDamagedAsync(token))
        {
            // The reset ends this session; the new data is loaded by an operation of its own.
            ResumeAfterReset();
            Status = Tr("破損した学校データを隔離して初期化しました。資料を選び直し、学校アカウントのデータを再取得してください。");
        }
        else { await ReloadAsync(token); Status = Tr("保存した学校データを読み込めました。"); }
    });

    /// <param name="updatedYear">School events that were just downloaded and are compared with the original PDF again, once.</param>
    private async Task ReloadAsync(CancellationToken token, int? updatedYear = null)
    {
        try
        {
            await ReloadSchoolAsync(token, updatedYear);
            _schoolReadFailed = _publicEventsOnly = false;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _schoolReadFailed = true;
            await ReloadPublicAsync(updatedYear);
            throw;
        }
    }
    /// <summary>Shows the public events and countdowns while the school data cannot be used.</summary>
    private async Task ReloadPublicAsync(int? updatedYear = null)
    {
        var (records, events) = await LoadPublicEventsAsync(CancellationToken.None);
        await LoadCountdownEventsAsync(records, CancellationToken.None);
        SavedEventYears = records.Keys.Order().ToArray(); EventRecords = records; PruneEventSourceChecks();
        Data = Data with { Events = events };
        _publicEventsOnly = true;
        RefreshCountdown(); SnapshotChanged?.Invoke();
        if (!_session.IsCancellationRequested) foreach (var year in records.Keys) _ = CheckEventSourceAsync(year, force: year == updatedYear);
    }
    private async Task<(Dictionary<int, SavedEvents> Records, List<SchoolEvent> Events)> LoadPublicEventsAsync(CancellationToken token)
    {
        var records = new Dictionary<int, SavedEvents>(); var events = new List<SchoolEvent>();
        await LoadPublisherStatusAsync(token);
        foreach (var year in AvailableEventYears(token))
            if (await LoadEventsAsync(year, token) is { } saved) { records[year] = saved; events.AddRange(saved.Payload.Project()); }
        return (records, events);
    }
    private async Task<MaterialSnapshot> LoadMaterialAsync(SchoolLease lease, MaterialKind kind, CancellationToken token)
    {
        async Task<(T? Value, bool Damaged)> Read<T>(string name) where T : class
        {
            try { return (await _school.ReadAsync<T>(lease, name + "." + kind, token), false); }
            catch (SchoolDataStore.InvalidPayloadException) { return (null, true); }
        }
        var source = await Read<SourceRecord>("selection"); var analysis = await Read<MaterialAnalysis>("analysis");
        if (analysis.Value is { Recovery: not null, Special: not null } saved)
        {
            // Keep the original and the adopted data on disk, but never feed
            // unverified clocks to the timetable, reminders or notifications.
            try
            {
                if (!await Task.Run(() => RecoveryConversion.VerifiedSpecial(saved, token), token)) analysis = (null, true);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException)) { analysis = (null, true); }
        }
        // A lost attempt only loses when it was made: the next check records it again.
        return new(source.Value, analysis.Value, (await Read<MaterialAttempt>("attempt")).Value, (await Read<MaterialAttempt>("acquisition")).Value,
            source.Damaged || analysis.Damaged);
    }
}
