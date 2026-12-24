using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Win.ViewModels;

/// Opening a delivered schedule notice at the week it is about.
public sealed partial class AppViewModel
{
    private ScheduleNotice? _requestedNotice;
    /// <summary>Why the opened notice does not show what it announced, until the user moves to another week.</summary>
    public string? NoticeMessage { get => Shown(field); private set; }
    public event Action? NotificationActivated;

    private string MappingRevision => MappingRecord?.ArchiveSha256 ?? "no-mapping";
    private void ForgetNotice() { _requestedNotice = null; NoticeMessage = null; }
    public void OpenTodayWeek() { ForgetNotice(); NavigationAnchor = Today; WeekStart = Today.Monday(); }
    /// <summary>A move by the user, which also ends a notice still waiting for its data.</summary>
    public void OpenWeek(DateOnly start) { ForgetNotice(); WeekStart = start; }

    /// <param name="notice">Null for a notice without a target, which opens the current week.</param>
    public void OpenNotice(ScheduleNotice? notice)
    {
        OpenTodayWeek();
        _requestedNotice = notice; ShowRequestedNotice();
        NotificationActivated?.Invoke();
    }
    /// Windows can start the app for a notice, so the request waits until the saved data is loaded.
    private void ShowRequestedNotice()
    {
        if (_requestedNotice is not { } notice || Locked || _displayPeriod is null) return;
        _requestedNotice = null;
        var kind = notice.Kind switch { "changes" => MaterialKind.Changes, "exam" => MaterialKind.Exam, _ => MaterialKind.ExamReturn };
        var document = HasCurrentAnalysis(kind) ? Materials[kind].Analysis!.SourceDigest : null;
        var classes = Preferences.SelectedClasses.ToHashSet();
        var upcoming = kind == MaterialKind.Changes
            ? Preferences.IncludesChanges ? Engine.Changes(classes, ChangeRange.Today, Today, Today.Monday())
                .Where(change => change.RetainedFrom is null && change.DetailPeriods is not null).Select(change => change.ChangeDate) : []
            : (Data.Specials ?? []).Where(special => special.Kind == kind).SelectMany(special => special.Lessons)
                .Where(lesson => classes.Contains(lesson.ClassName)).Select(lesson => lesson.Date);
        var target = notice.Target(Today, document, ScheduleNotice.SelectionRevision(classes, Preferences.International, MappingRevision),
            Preferences.IncludesChanges && classes.Count > 0, upcoming.Select(date => SchoolDate.TryParse(date, out var day) ? day : (DateOnly?)null).OfType<DateOnly>());
        NavigationAnchor = Today; WeekStart = Today.Monday();
        var bounds = Engine.ReachableWeeks(Today, Preferences.SelectedClasses);
        if (target is { } day && day.Monday() >= bounds.Lower && day.Monday() <= bounds.Upper)
        {
            WeekStart = day.Monday();
            NoticeMessage = notice.Edition(document) == NoticeEdition.Same ? null : Key("現在保存している時間割を表示しています。");
        }
        else NoticeMessage = Key("通知の対象を現在の時間割で確認できません。");
    }
}
