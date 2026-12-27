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
    private Button LessonButton(DateOnly day, DayCard card, out Action<double>? fit, bool home = false, bool showTime = true, int lane = 0, int index = 0)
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
        var title = change is null ? Tr("授業詳細") : Tr("時間割変更");
        var button = home ? Button(names.Subject, () => Dialog(title, LessonDetails(day, card)), id)
            : WeekDetailButton(names.Subject, new(id, ClassNames(card.Classes) + (change?.CanonicalText ?? block.SourceText), title, () => LessonDetails(day, card)));
        var content = new StackPanel { Spacing = home ? 6 : 4 };
        var badges = new List<TextBlock>();
        if (change is { KindLabel.Length: > 0 })
        {
            var kind = Text("↻ " + Tr(change.KindLabel), home ? 13 : 12);
            kind.Foreground = WarningBrush; badges.Add(kind);
        }
        else if (change is not null)
        {
            var icon = Text("↻", 13); icon.Foreground = WarningBrush; badges.Add(icon);
        }
        if (change?.RetainedFrom is not null) badges.Add(SettingsDescription(Tr("前回結果")));
        if (inProgress) { var progress = Text(Tr("授業中"), 12); progress.Foreground = ActionBrush; badges.Add(progress); }
        FrameworkElement? labels = null;
        foreach (var badge in badges)
        {
            badge.IsTextSelectionEnabled = false; badge.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            if (!home) badge.TextAlignment = TextAlignment.Center;
            labels = labels is null ? badge : TimetableControlRow(labels, badge);
        }
        if (labels is not null) content.Children.Add(labels);
        fit = null;
        if (!home && change is { KindLabel.Length: > 0 })
        {
            var label = Tr(change.KindLabel);
            var badge = badges[0];
            var needed = NaturalWidth(badge.Text, 12, true);
            fit += width => badge.Text = (width >= needed ? "↻ " : "↻\n") + label;
        }
        if (change?.IsCancellation != true)
        {
            var source = home ? names.DetailSubject : names.Subject.Trim();
            if (source.Length == 0) source = Tr("変更を確認");
            if (home && block.Content is SpecialContent) source = source.ReplaceLineEndings(" ");
            var original = DisplayText.CellSubject(source);
            var subject = Text(original, home ? 20 : 14);
            subject.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            if (!home && change is null) { subject.MaxLines = 2; subject.TextTrimming = TextTrimming.CharacterEllipsis; }
            if (!home && change is not null)
            {
                var shortName = _model.Mappings?.ShortSubject(change, _model.Data.Timetable?.Lessons ?? []);
                fit += width => subject.Text = DisplayText.ChangeCardSubject(original, shortName is null ? null : DisplayText.CellSubject(shortName),
                    value => NaturalWidth(value, 14, true) <= width);
            }
            content.Children.Add(subject);
        }
        if ((showTime || change?.IsCancellation == true) && !home && time is not null)
        {
            var clock = SettingsDescription(DateText.Times(time.Start, time.End));
            clock.TextWrapping = TextWrapping.NoWrap;
            var natural = NaturalWidth(clock.Text, 12);
            fit += width => clock.FontSize = 12 * Math.Min(1, width / Math.Max(1, natural));
            content.Children.Add(clock);
        }
        var teacher = block.Content is SpecialContent ? names.Teacher.ReplaceLineEndings(" ") : DisplayText.Metadata(names.Teacher);
        var room = block.Content is SpecialContent ? names.Room : DisplayText.Metadata(names.Room);
        if (home)
        {
            var metadata = string.Join(Tr("・"), new[] { teacher, room }.Where(value => value.Length > 0).Select(DisplayText.Continuous));
            if (metadata.Length > 0) content.Children.Add(SettingsDescription(metadata));
        }
        else
        {
            foreach (var value in new[] { teacher, room }.Where(value => value.Length > 0))
            {
                var original = DisplayText.Continuous(value);
                var text = Text(original, 12);
                text.MaxLines = 1; text.TextTrimming = TextTrimming.CharacterEllipsis;
                if (value == room)
                {
                    var natural = NaturalWidth(original, 12);
                    fit += width => text.Text = natural <= width ? original : DisplayText.HalfWidthKana(original);
                }
                content.Children.Add(text);
            }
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
            var timeColumn = new StackPanel { Spacing = 6, MinWidth = 84, MaxWidth = 130, VerticalAlignment = VerticalAlignment.Center };
            var timeLabel = Text(DisplayText.PeriodTime(time), 14);
            timeLabel.IsTextSelectionEnabled = false; timeLabel.TextAlignment = TextAlignment.Center; timeColumn.Children.Add(timeLabel);
            row.Children.Add(timeColumn); Grid.SetColumn(content, 1); row.Children.Add(content); button.Content = row;
            button.Padding = new Thickness(20, 16, 20, 16); button.MinHeight = 112; button.CornerRadius = new CornerRadius(10);
            if (inProgress) { button.BorderThickness = new Thickness(3, 0, 0, 0); button.BorderBrush = ActionBrush; }
        }
        button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var periods = block.StartPeriod == block.EndPeriod ? Trf($"{block.StartPeriod}限") : Trf($"{block.StartPeriod}限から{block.EndPeriod}限");
        AutomationProperties.SetName(button, Trf($"{DateText.MonthDay(day)}、{ClassNames(card.Classes)}、{periods}、{DisplayText.Accessibility(names, time, change is null ? null : change.RetainedFrom is null ? change.Heading : Trf($"前回結果の{change.Heading}"))}{(inProgress ? Tr("、授業中") : "")}"));
        if (!home && _reboundDetail?.Id == id)
        {
            button.BorderThickness = new Thickness(3); button.BorderBrush = ActionBrush;
            var selected = CenteredText("✓ " + Tr("選択中"), 12, true); selected.IsTextSelectionEnabled = false;
            content.Children.Insert(0, selected);
            AutomationProperties.SetName(button, Tr("選択中") + Tr("、") + AutomationProperties.GetName(button));
        }
        return button;
    }
    private static double NaturalWidth(string value, double size, bool bold = false)
    {
        var sample = CenteredText(value, size, bold);
        sample.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(sample.DesiredSize.Width);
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
    private static string MaterialTitle(MaterialKind kind) => kind switch
    {
        MaterialKind.Timetable => Tr("通常時間割"), MaterialKind.Changes => Tr("時間割変更"),
        MaterialKind.Exam => Tr("試験時間割"), _ => Tr("試験返却時間割")
    };
    private TextBlock ScheduleWarning(string message)
    {
        var warning = Text("⚠ " + message); warning.Foreground = WarningBrush;
        AutomationProperties.SetName(warning, message);
        return warning;
    }
    private Button MaterialLink(MaterialKind kind, string? id = null) =>
        SettingsRow(Trf($"{MaterialTitle(kind)}の資料を確認"), () => OpenPage("material." + kind), id ?? "schedule-source-" + kind);
    private IEnumerable<(MaterialKind Kind, string Message)> ScheduleFailures()
    {
        var year = ChangeNormalizer.EffectiveSchoolYear(_model.Preferences.DefaultSchoolYear, _model.Today);
        foreach (var (kind, snapshot) in _model.Materials)
        {
            if (!snapshot.NeedsAttention(kind, year)) continue;
            var reason = snapshot.Damaged ? Tr("保存内容を読み込めません")
                : snapshot.AcquisitionAttempt?.Failure is not null ? Tr("取得失敗")
                : snapshot.ParseAttempt?.Failure is not null ? Tr("解析失敗") : Tr("未解析");
            var status = snapshot.Analysis switch
            {
                null => Tr("未反映"),
                { IsPartial: true, ScheduleChanges: not { Count: > 0 } } => Tr("前回も対象クラス確認待ち"),
                _ => Tr("前回結果を表示")
            };
            yield return (kind, Trf($"{MaterialTitle(kind)}：{reason}（{status}）"));
        }
    }
    private void AddMaterialWarnings()
    {
        var failures = ScheduleFailures().ToArray();
        if (_model.ScheduleReadFailed)
        {
            Add(ScheduleWarning(Tr("データを読み込めませんでした。")));
            Add(OperationButton(Tr("再試行"), _model.RetryScheduleReadAsync, "home-retry-schedule"));
        }
        if (failures.Length == 0) return;
        var links = Panel();
        foreach (var (kind, message) in failures)
        {
            Add(Identified(ScheduleWarning(message), "home-material-warning-" + kind));
            links.Children.Add(MaterialLink(kind));
        }
        var damaged = failures.Where(item => _model.Materials[item.Kind].Damaged).ToArray();
        if (damaged.Length > 0)
        {
            var label = damaged.All(item => item.Kind is MaterialKind.Exam or MaterialKind.ExamReturn)
                ? Tr("試験・返却資料を再読み込み") : Tr("再読み込み");
            Add(OperationButton(label, _model.RetryScheduleReadAsync, "home-reload-materials"));
        }
        links.Children.Add(IconButton(Tr("取得・解析の状況を確認"), "document", () => OpenPage("materials"), "schedule-material-warnings"));
        AddWarningSummary(links, Trf($"確認が必要な時間割ファイル（{failures.Length}件）"));
    }
    private readonly HashSet<string> _expandedMaterialWarnings = [];
    private void AddWarningSummary(StackPanel warnings, string warningTitle)
    {
        var header = ScheduleWarning(warningTitle); header.IsTextSelectionEnabled = false;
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
        TitleText(Tr("たくポケ"), "page-home");
        Add(OperationControl(IconButton(Tr("更新を確認"), "refresh", _model.RefreshAsync, "refresh-home")));
        var updates = Enum.GetValues<DataSet>().Where(_model.HasUpdate).Select(AppViewModel.DataSetTitle).ToArray();
        if (updates.Length > 0) Add(SettingsRow(Trf($"{string.Join(Tr("・"), updates)}に更新があります"), () => OpenPage("account"), "home-updates", icon: "refresh"));
        if (_model.SharedCheckFailed) Add(ScheduleNotice(Tr("更新を確認できませんでした"), "", Tr("もう一度確認"), "refresh", _model.RefreshAsync));
        var classes = _model.Preferences.SelectedClasses;
        var engine = _model.HomeEngine; var day = _model.Today; var plan = engine.Plan(day);
        var activity = new List<HomeActivityInterval>();
        var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(9));
        var heading = ScheduleHeading(Tr("今日の予定"), "calendar"); heading.VerticalAlignment = VerticalAlignment.Center;
        Add(TimetableControlRow(heading, IconButton(Tr("時間割を見る"), "calendar", () => { _model.OpenTodayWeek(); Navigation.SelectedItem = Navigation.MenuItems[2]; return Task.CompletedTask; }, "home-timetable")));
        var date = Panel(SettingsSectionTitle(DateText.MonthDayWithWeekday(day))); date.Spacing = 6;
        if (plan.Events.Count > 0) date.Children.Add(Identified(SettingsDescription(DisplayText.FullWidthKana(string.Join(Tr("・"), plan.Events.Select(item => item.Title)))), "home-school-events"));
        Add(date);
        AddMaterialWarnings();
        foreach (var eventWarning in _model.ScheduleEventWarnings([day.SchoolYear()])) Add(ScheduleWarning(eventWarning));
        if (_model.EventReadFailed(day.SchoolYear())) Add(OperationButton(Tr("学校行事を再読み込み"), _model.RetryScheduleReadAsync, "home-reload-events"));
        if (plan.WeekdayOverrideWarning is { } overrideWarning) Add(ScheduleWarning(overrideWarning));
        AddMissingData(classes.Length > 0 && _model.Data.Changes is null, !_model.EventReadFailed(day.SchoolYear()) && !_model.SavedEventYears.Contains(day.SchoolYear()));
        if (classes.Length == 0) Add(IconButton(Tr("クラスを選択"), "people", ChooseClasses));
        else
        {
            var sharedRows = new HashSet<(int, ChangeEditionProvenance?, int, int)>();
            foreach (var cls in classes)
            {
                var className = Text(ClassSelection.Display(cls), 18); className.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                var group = Panel(className); var missing = engine.MissingMessages(day, cls); var blocks = engine.Blocks(day, cls, classes);
                var pending = engine.PendingTargets([cls], day);
                if (blocks.Count == 0 && plan.EmptyLessonMessage(_model.Data.Changes is not null && _model.HasCurrentAnalysis(MaterialKind.Changes),
                    _model.SavedEventYears.Contains(day.SchoolYear()), missing.Count > 0, pending.Count > 0) is { } empty) group.Children.Add(SettingsDescription(empty));
                if (_model.Mappings is null && _model.DamagedData.Contains(DataSet.Mapping))
                {
                    group.Children.Add(ScheduleWarning(Tr("名称データを読み込めません。資料に記載された名称で表示しています。")));
                    group.Children.Add(OperationButton(Tr("再試行"), _model.RetryScheduleReadAsync, "home-reload-mapping-" + Uri.EscapeDataString(cls)));
                }
                foreach (var message in missing) group.Children.Add(ScheduleWarning(message));
                if (pending.Count > 0) group.Children.Add(PendingWarning(pending, "home-change-pending-targets"));
                if (missing.Count > 0) group.Children.Add(IconButton(Tr("時間割ファイルを確認"), "document", () => OpenPage("materials")));
                var sharedIndex = group.Children.Count;
                for (var index = 0; index < blocks.Count; index++)
                {
                    var block = blocks[index];
                    // One workbook row for both classes is shown in full once, and as a link in the other class.
                    if (TimetableEngine.SharedChange(block) is { } shared && !sharedRows.Add(shared))
                    {
                        var change = ((ChangeContent)block.Content).Change;
                        group.Children.Insert(sharedIndex++, Button(Trf($"{change.DisplayPeriod}の共通の変更{(change.RetainedFrom is null ? "" : Tr("（前回結果）"))}"), () => ChangeDetail(change), $"home-shared-change-{Uri.EscapeDataString(cls)}-{index}"));
                    }
                    else group.Children.Add(LessonButton(day, new([block], [cls], false), out _, home: true, index: index));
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
    private StackPanel LessonDetails(DateOnly day, DayCard card)
    {
        var (cls, block) = (card.Classes[0], card.Block);
        if (block.Content is ChangeContent change)
            return ChangeDetails(change.Change, card.Blocks.Skip(1).Select(item => ((ChangeContent)item.Content).Change).ToArray());
        var names = _model.Presentation.Names(cls, block); var time = _model.Engine.CardTime(day, card);
        var kind = block.Content is SpecialContent special ? MaterialTitle(special.Kind) : Tr("通常の授業");
        var panel = Panel(SettingsSectionTitle(kind),
            ScheduleDetailRow(Tr("日付"), DateText.Full(day)),
            ScheduleDetailRow(Tr("クラス"), ClassNames(card.Classes)), ScheduleDetailRow(Tr("時限"), PeriodCaption(block.StartPeriod, block.EndPeriod)));
        if (time is not null || block.Content is NormalContent) panel.Children.Add(ScheduleDetailRow(Tr("時刻"), time?.Display ?? Tr("未確認")));
        panel.Children.Add(ScheduleDetailRow(Tr("科目"), ScheduleValue(names.DetailSubject)));
        panel.Children.Add(ScheduleDetailRow(Tr("教員"), ScheduleValue(names.DetailTeacher)));
        panel.Children.Add(ScheduleDetailRow(Tr("教室"), ScheduleValue(names.DetailRoom)));
        if (block.Content is SpecialContent || card.Classes.Count > 1)
            panel.Children.Add(new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(DisplayText.FullWidthKana(block.SourceText)) });
        if (block.Content is NormalContent normal) AddSyllabus(panel, names.DetailSubject, normal.Lesson.ClassName, day);
        return panel;
    }
}
