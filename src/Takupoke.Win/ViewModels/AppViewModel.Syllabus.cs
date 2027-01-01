using Takupoke.Core;
using Takupoke.Infrastructure.Api;

namespace Takupoke.Win.ViewModels;

/// <summary>The syllabus of the one department in use, for reading inside the app.</summary>
public sealed partial class AppViewModel
{
    private int _departmentRequests;
    private Task _departmentRefresh = Task.CompletedTask;
    /// <summary>Automated tests reach the network only through a handler of their own.</summary>
    private bool ChecksPublicData => _statusNetwork || File.Exists(Path.Combine(Root, "offline-auth-mode.txt"));

    private static SyllabusScope ScopeOf(UserPreferences preferences, DateOnly day) =>
        new(preferences.SyllabusDepartment, preferences.SelectedClasses, day.SchoolYear());
    /// <summary>Whose syllabus the Learning page shows today.</summary>
    public SyllabusScope CurrentSyllabusScope => ScopeOf(Preferences, Today);
    private SyllabusLibrary? SyllabusOn(DateOnly day) => ScopeOf(Preferences, day) is var scope
        && _departmentSyllabus.Library is { } library && library.Belongs(scope.DepartmentId, scope.SchoolYear) ? library : null;
    /// <summary>The syllabus to show; null while this department and school year have none on the PC.</summary>
    public SyllabusLibrary? CurrentSyllabus => SyllabusOn(Today);
    /// <summary>What to offer beside the links.</summary>
    public LearningEntrance LearningEntrance => CurrentSyllabusScope.Entrance(CurrentSyllabus is not null, DepartmentCheck?.Distributed == true);
    /// <summary>Where a lesson of <paramref name="day"/> leads. Null without a syllabus of its school year: then nothing is shown.</summary>
    public LessonSyllabus? FindLessonSyllabus(string subject, string className, DateOnly day) =>
        SyllabusOn(day) is { } library ? SyllabusLookup.Destination(subject, className, library) : null;

    private DepartmentSyllabusCheck? DepartmentCheck => _departmentSyllabus.LastCheck is { } check
        && check.Target == DepartmentSyllabusTarget.From(CurrentSyllabusScope) ? check : null;
    private ApiFailure? DepartmentSyllabusFailure => DepartmentCheck?.Failure;
    /// <summary>When <see cref="CurrentSyllabus"/> was last confirmed to be the distributed one.</summary>
    public DateTimeOffset? DepartmentSyllabusCheckedAt => CurrentSyllabus is null ? null : DepartmentCheck?.CheckedAt;
    /// <summary>The state of <see cref="CurrentSyllabus"/> alone. A failure is also part of the syllabus row of the distributed data.</summary>
    public StatusPresentation DepartmentSyllabusStatus
    {
        get
        {
            var acquired = CurrentSyllabus is not null;
            return StatusPresentation.Downloaded(StatusPresentation.Distributed(acquired, updateAvailable: false, DepartmentSyllabusFailure is not null,
                Checking(DataSet.Syllabus), DepartmentSyllabusCheckedAt is null ? null : true), acquired, DepartmentCheck?.Updated == true);
        }
    }

    private async Task RefreshSharedAsync(IReadOnlyList<DataSet> kinds, bool force, CancellationToken token)
    {
        var shared = _shared.RefreshAsync(kinds, force, token);
        var department = kinds.Contains(DataSet.Syllabus) ? _departmentSyllabus.RefreshAsync(() => CurrentSyllabusScope, force, token)
            : Task.FromResult<DepartmentSyllabusCheck?>(null);
        await Task.WhenAll(shared, department);
        ApplyRevisionCheck(await shared);
        if ((await department)?.Updated == true) _adopted.Add(DataSet.Syllabus);
    }

    /// <summary>A changed class or department is checked at once, without the progress of an operation.</summary>
    private void FollowSyllabusScope(UserPreferences previous)
    {
        if (DepartmentSyllabusTarget.From(ScopeOf(previous, Today)) == DepartmentSyllabusTarget.From(CurrentSyllabusScope)) return;
        if (Locked || _refreshPause == RefreshPause.User || _displayPeriod is null || _statusLifetime.IsCancellationRequested || !ChecksPublicData) return;
        _departmentRefresh = Task.WhenAll(_departmentRefresh, RefreshDepartmentAsync());
    }
    private async Task RefreshDepartmentAsync()
    {
        var epoch = PrivateEpoch;
        var before = (_departmentSyllabus.Library, DepartmentSyllabusFailure, LearningEntrance);
        _departmentRequests++; StatusChanged?.Invoke();
        try
        {
            if ((await _departmentSyllabus.RefreshAsync(() => CurrentSyllabusScope, force: false, OperationToken()))?.Updated == true) _adopted.Add(DataSet.Syllabus);
        }
        catch { /* The next check tries again. A damaged store is told by its own message. */ }
        finally { _departmentRequests--; }
        if (_statusLifetime.IsCancellationRequested) return;
        if (epoch == PrivateEpoch && before != (_departmentSyllabus.Library, DepartmentSyllabusFailure, LearningEntrance)) SnapshotChanged?.Invoke();
        StatusChanged?.Invoke();
    }
}
