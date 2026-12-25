using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Materials;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private Button LessonButton(DateOnly day, DayCard card, bool home = false, bool showTime = true, int lane = 0, int index = 0)
    {
        var (cls, block) = (card.Classes[0], card.Block);
        var names = _model.Presentation.Names(cls, block, home); var engine = home ? _model.HomeEngine : _model.Engine;
        var time = engine.CardTime(day, card);
        var inProgress = home && engine.IsInProgress(day, cls, block, DateTimeOffset.UtcNow);
        var change = (block.Content as ChangeContent)?.Change;
        var contentKind = block.Content switch
        {
            ChangeContent { Change.IsCancellation: true } => "cancelled",
            ChangeContent { Change.IsMakeup: true } => "makeup",
            ChangeContent => "change",
            SpecialContent special => special.Kind.ToString().ToLowerInvariant(),
            _ => "normal"
        };
        var id = $"lesson-{(home ? "home" : "week")}-{day.Iso()}-{Uri.EscapeDataString(cls)}-{block.StartPeriod}-{block.EndPeriod}-{contentKind}-{lane}-{index}";
        var button = Button(names.Subject, () => LessonDetail(day, card), id);
        var content = new StackPanel { Spacing = home ? 6 : 4, HorizontalAlignment = home ? HorizontalAlignment.Stretch : HorizontalAlignment.Center };
        // A 「-」 row has no kind name; the color of the card still marks it.
        if (change is { KindLabel.Length: > 0 }) { var kind = Text(Tr(change.KindLabel), home ? 13 : 12); kind.Foreground = WarningBrush; content.Children.Add(kind); }
        if (change?.RetainedFrom is not null) content.Children.Add(Text(Tr("前回結果"), home ? 13 : 12));
        if (inProgress) { var progress = Text(Tr("授業中"), 12); progress.Foreground = ActionBrush; content.Children.Add(progress); }
        if (change?.IsCancellation != true)
        {
            var source = names.Subject.Trim().Length == 0 ? Tr("変更を確認") : names.Subject.Trim();
            var subject = Text(home ? DisplayText.Continuous(source) : DisplayText.CellSubject(source), home ? 20 : 14);
            if (!home) { subject.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; subject.MaxLines = 2; subject.TextTrimming = TextTrimming.CharacterEllipsis; }
            if (change is not null && !home)
            {
                button.SizeChanged += (_, _) =>
                {
                    var shortName = _model.Mappings?.ShortSubject(change, _model.Data.Timetable?.Lessons ?? []);
                    var width = button.ActualWidth - button.Padding.Left - button.Padding.Right - button.BorderThickness.Left - button.BorderThickness.Right;
                    if (width <= 0) return;
                    bool Fits(string value)
                    {
                        var measure = Text(value, subject.FontSize); measure.FontWeight = subject.FontWeight;
                        var line = Text("国", subject.FontSize); line.FontWeight = subject.FontWeight;
                        line.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                        measure.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                        return measure.DesiredSize.Height <= line.DesiredSize.Height * 2 + 0.5;
                    }
                    subject.Text = DisplayText.ChangeCardSubject(DisplayText.CellSubject(source), shortName is null ? null : DisplayText.CellSubject(shortName), Fits);
                };
            }
            content.Children.Add(subject);
        }
        if ((showTime || change?.IsCancellation == true) && !home && time is not null) content.Children.Add(Text(time.Display, 12));
        var teacher = block.Content is SpecialContent && !home ? names.Teacher : DisplayText.Metadata(names.Teacher);
        var room = block.Content is SpecialContent && !home ? names.Room : DisplayText.Metadata(names.Room);
        foreach (var metadata in new[] { teacher, room }.Where(value => value.Length > 0))
        {
            var text = Text(DisplayText.Continuous(metadata), home ? 15 : 12);
            if (!home) { text.MaxLines = 1; text.TextTrimming = TextTrimming.CharacterEllipsis; }
            content.Children.Add(text);
        }
        foreach (var text in content.Children.OfType<TextBlock>()) text.IsTextSelectionEnabled = false;
        if (!home)
        {
            foreach (var text in content.Children.OfType<TextBlock>()) text.TextAlignment = TextAlignment.Center;
            if (change is not null) button.Foreground = WarningBrush;
            button.Content = content; button.Padding = new Thickness(12, 10, 12, 10); button.Margin = new Thickness(3); button.CornerRadius = new CornerRadius(10);
            button.VerticalContentAlignment = VerticalAlignment.Center;
        }
        else
        {
            var row = new Grid { ColumnSpacing = 20 }; row.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var timeColumn = new StackPanel { Spacing = 6, MinWidth = 84, VerticalAlignment = VerticalAlignment.Center };
            var periodLabel = Text(PeriodCaption(block.StartPeriod, block.EndPeriod), 13); periodLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var timeLabel = Text(DisplayText.PeriodTime(time), 14);
            foreach (var text in new[] { periodLabel, timeLabel }) { text.IsTextSelectionEnabled = false; text.TextAlignment = TextAlignment.Center; timeColumn.Children.Add(text); }
            row.Children.Add(timeColumn); Grid.SetColumn(content, 1); row.Children.Add(content); button.Content = row;
            button.Padding = new Thickness(20, 16, 20, 16); button.MinHeight = 112; button.CornerRadius = new CornerRadius(10);
            if (inProgress) { button.BorderThickness = new Thickness(3, 0, 0, 0); button.BorderBrush = ActionBrush; }
        }
        button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var periods = block.StartPeriod == block.EndPeriod ? Trf($"{block.StartPeriod}限") : Trf($"{block.StartPeriod}限から{block.EndPeriod}限");
        AutomationProperties.SetName(button, Trf($"{DateText.MonthDay(day)}、{ClassNames(card.Classes)}、{periods}、{DisplayText.Accessibility(names, time, change is null ? null : change.RetainedFrom is null ? change.Heading : Trf($"前回結果の{change.Heading}"))}{(inProgress ? Tr("、授業中") : "")}"));
        return button;
    }
    private static string PeriodCaption(int start, int end) => start == end ? Trf($"{start}限") : Trf($"{start}〜{end}限");
    private static string ScheduleValue(string value) => string.IsNullOrWhiteSpace(value) ? Tr("記載なし") : DisplayText.Continuous(value);
    private StackPanel ScheduleHeading(string title, string icon)
    {
        var heading = Text(title, 22); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { FluentIcon(icon, 22), heading } };
    }
    private Border ScheduleNotice(string title, string message, string action, string icon, Func<Task> run)
    {
        var heading = Text(title, 18); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var content = Panel(heading);
        if (message.Length > 0) content.Children.Add(Text(message));
        content.Children.Add(IconButton(action, icon, run));
        return Card(content);
    }
    private static Grid ScheduleDetailRow(string label, string value)
    {
        var row = new Grid { ColumnSpacing = 20, Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(92) }); row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var caption = Text(label); caption.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        row.Children.Add(caption); var detail = Text(value); Grid.SetColumn(detail, 1); row.Children.Add(detail); return row;
    }
    private readonly HashSet<string> _expandedMaterialWarnings = [];
    private void AddMaterialWarnings()
    {
        var stale = _model.Materials.Where(item => item.Value.NeedsAttention(item.Key,
            ChangeNormalizer.EffectiveSchoolYear(_model.Preferences.DefaultSchoolYear, _model.Today)))
            .ToArray();
        if (stale.Length == 0) return;
        var warnings = Panel(ScheduleHeading(Tr("時間割ファイルの確認が必要です"), "info"));
        foreach (var item in stale)
            warnings.Children.Add(Text(AppViewModel.MaterialLabel(item.Key) + (item.Value.Analysis is null
                ? Tr("：取得・解析を完了できていないため、授業に反映していません。")
                : Tr("：最新の内容を反映できていません。前回の正常な解析結果を表示しています。"))));
        warnings.Children.Add(IconButton(Tr("取得・解析の状況を確認"), "document", () => OpenPage("materials"), "schedule-material-warnings"));
        var warningTitle = Trf($"確認が必要な時間割ファイル（{stale.Length}件）");
        var header = Text(warningTitle); header.IsTextSelectionEnabled = false;
        var expander = new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = header, Content = warnings, HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = _expandedMaterialWarnings.Contains(_page) };
        AutomationProperties.SetName(expander, warningTitle);
        var warningPage = _page;
        expander.Expanding += (_, _) => _expandedMaterialWarnings.Add(warningPage);
        expander.Collapsed += (_, _) => _expandedMaterialWarnings.Remove(warningPage);
        AutomationProperties.SetAutomationId(expander, "schedule-material-warning-summary");
        Add(expander);
    }
    private void BuildHome()
    {
        TitleText(Tr("ホーム"), "page-home");
        Add(OperationControl(IconButton(Tr("更新を確認"), "refresh", _model.RefreshAsync, "refresh-home")));
        var updates = _model.Revisions.Where(p => p.Value.Changed && (p.Key == DataSet.Times || _model.HasData(p.Key))).Select(p => AppViewModel.DataSetTitle(p.Key)).ToArray();
        if (updates.Length > 0) Add(ScheduleNotice(Tr("新しいデータがあります"), Trf($"{string.Join(Tr("・"), updates)}を取得できます。"), Tr("データを取得"), "download", () => OpenPage("account")));
        if (_model.RevisionFailures.Count > 0) Add(ScheduleNotice(Tr("更新を確認できませんでした"), Tr("通信状況を確認して、もう一度お試しください。保存済みのデータはそのまま使えます。"), Tr("もう一度確認"), "refresh", _model.RefreshAsync));
        var classes = _model.Preferences.SelectedClasses;
        var engine = _model.HomeEngine; var day = _model.Today; var plan = engine.Plan(day);
        var activity = new List<HomeActivityInterval>();
        var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(9));
        var heading = ScheduleHeading(Tr("今日の予定"), "calendar"); heading.VerticalAlignment = VerticalAlignment.Center;
        Add(TimetableControlRow(heading, IconButton(Tr("時間割を見る"), "calendar", () => { _model.OpenTodayWeek(); Navigation.SelectedItem = Navigation.MenuItems[2]; return Task.CompletedTask; }, "home-timetable")));
        var date = Panel(Text(DateText.FullWithWeekday(day), 18)); date.Spacing = 6;
        if (plan.Events.Count > 0) date.Children.Add(Identified(SettingsDescription(DisplayText.FullWidthKana(string.Join(Tr("・"), plan.Events.Select(item => item.Title)))), "home-school-events"));
        Add(date);
        AddMaterialWarnings();
        if (_model.EventsWarning is { } eventWarning) Add(Card(Text(eventWarning)));
        if (_model.EventsUpdateMessage is { } eventFailure) Add(Card(Text(eventFailure)));
        if (_model.EventStorageMessage is { } storageFailure) Add(Card(Text(storageFailure)));
        if (plan.WeekdayOverrideWarning is { } overrideWarning) Add(Card(Text(overrideWarning)));
        AddMissingData(classes.Length > 0 && _model.Data.Changes is null, !_model.SavedEventYears.Contains(day.SchoolYear()));
        if (classes.Length == 0) Add(ScheduleNotice(Tr("クラスを選んでください"), "", Tr("クラスを選択"), "people", ChooseClasses));
        else
        {
            var sharedRows = new HashSet<(int, ChangeEditionProvenance?, int, int)>();
            foreach (var cls in classes)
            {
                var className = Text(ClassSelection.Display(cls), 18); className.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                var group = Panel(className); var missing = engine.MissingMessages(day, cls); var blocks = engine.Blocks(day, cls, classes);
                var pending = engine.PendingTargets([cls], day);
                if (missing.Count == 0 && blocks.Count == 0 && pending.Count == 0 && _model.Data.Changes is not null && _model.SavedEventYears.Contains(day.SchoolYear())) group.Children.Add(Text(Tr("今日は授業がありません。")));
                foreach (var message in missing) group.Children.Add(Text(message));
                if (pending.Count > 0) group.Children.Add(PendingWarning(pending, "home-change-pending-targets"));
                if (missing.Count > 0) group.Children.Add(IconButton(Tr("時間割ファイルを確認"), "document", () => OpenPage("materials")));
                for (var index = 0; index < blocks.Count; index++)
                {
                    var block = blocks[index];
                    // One workbook row for both classes is shown in full once, and as a link in the other class.
                    if (TimetableEngine.SharedChange(block) is { } shared && !sharedRows.Add(shared))
                    {
                        var change = ((ChangeContent)block.Content).Change;
                        group.Children.Add(Button(Trf($"{change.DisplayPeriod}の共通の変更{(change.RetainedFrom is null ? "" : Tr("（前回結果）"))}"), () => ChangeDetail(change), $"home-shared-change-{Uri.EscapeDataString(cls)}-{index}"));
                    }
                    else group.Children.Add(LessonButton(day, new([block], [cls], false), home: true, index: index));
                    foreach (var range in engine.ActivityMinuteRanges(day, cls, block))
                        activity.Add(new(cls.Length + ":" + cls + ":" + index, midnight.AddMinutes(range.Start), midnight.AddMinutes(range.End)));
                }
                Add(Card(group));
            }
        }
        AddPersonalHome(day);
        _model.ConfigureHomeClock(activity);
        AddCountdownHome();
        var favorites = _model.Links?.Items.Where(i => i.Visible && _model.Preferences.FavoriteIds.Contains(i.Id) && !_model.Preferences.HiddenIds.Contains(i.Id)).ToArray() ?? [];
        if (favorites.Length > 0) { Add(ScheduleHeading(Tr("お気に入り"), "star")); foreach (var item in favorites) Add(LinkButton(item)); }
        var recommended = _model.Links?.Recommendations(_model.Preferences.HiddenIds).ToArray() ?? [];
        if (recommended.Length > 0) { Add(ScheduleHeading(Tr("おすすめ"), "link")); foreach (var item in recommended) Add(LinkButton(item)); }
    }
    private async Task LessonDetail(DateOnly day, DayCard card)
    {
        var (cls, block) = (card.Classes[0], card.Block);
        if (block.Content is ChangeContent change) { await ChangeDetail(change.Change, card.Blocks.Skip(1).Select(item => ((ChangeContent)item.Content).Change).ToArray()); return; }
        var names = _model.Presentation.Names(cls, block); var time = _model.Engine.CardTime(day, card);
        var panel = Panel(Text(ScheduleValue(names.DetailSubject), 24),
            ScheduleDetailRow(Tr("日付"), DateText.FullWithWeekday(day)),
            ScheduleDetailRow(Tr("クラス"), ClassNames(card.Classes)), ScheduleDetailRow(Tr("時限"), PeriodCaption(block.StartPeriod, block.EndPeriod)),
            ScheduleDetailRow(Tr("時刻"), time?.Display ?? Tr("未確認")), ScheduleDetailRow(Tr("教員"), ScheduleValue(names.DetailTeacher)),
            ScheduleDetailRow(Tr("教室"), ScheduleValue(names.DetailRoom)),
            new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("PDFの記載名"), Content = Text(Trf($"科目：{names.Subject}\n教員：{names.Teacher}\n教室：{names.Room}")) });
        if (block.Content is NormalContent normal)
        {
            panel.Children.Add(new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(normal.Lesson.SourceText) });
            AddSyllabus(panel, names.DetailSubject, normal.Lesson.ClassName, day);
        }
        if (block.Content is SpecialContent special) panel.Children.Add(new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(string.Join("\n", special.Lesson.Lines)) });
        await Dialog(Tr("授業詳細"), panel);
    }
}
