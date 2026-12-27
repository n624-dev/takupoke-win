using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private static string NoAnalysis(MaterialKind kind) => kind == MaterialKind.Changes ? Tr("まだ正常な解析結果はありません。") : Tr("解析結果がありません。");
    private void BuildAnalysis(MaterialKind kind)
    {
        TitleText(Trf($"{AppViewModel.MaterialLabel(kind)}の解析結果"), "page-analysis-" + kind);
        Add(IconButton(Tr("資料の詳細に戻る"), "back", () => OpenPage("material." + kind)));
        var analysis = _model.Materials.GetValueOrDefault(kind)?.Analysis;
        if (analysis is null) { Add(Card(SettingsDescription(NoAnalysis(kind)))); return; }
        var source = Panel(DataField(Tr("解析した資料"), analysis.SourceName));
        if (AnalysisWarning(kind, analysis.ParserVersion) is { } warning) source.Children.Add(warning);
        Add(Card(source));
        var rows = new List<UIElement>();
        if (kind is MaterialKind.Timetable or MaterialKind.Changes)
        {
            var selected = (kind == MaterialKind.Timetable ? _model.Preferences.TimetableAnalysisClasses : _model.Preferences.ChangeAnalysisClasses).FirstOrDefault() ?? "";
            var available = kind == MaterialKind.Timetable ? analysis.Timetable?.Lessons.Select(l => l.ClassName).Distinct().Order().ToArray() ?? []
                : (analysis.ScheduleChanges ?? []).Select(c => c.DisplayClassName)
                    .Concat(ClassSelection.Candidates.Where(cls => analysis.UnresolvedChanges?.Any(target => target.Scope.Includes(cls)) == true)).Distinct().Order().ToArray();
            var picker = new ComboBox { Header = Tr("クラス"), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
            picker.Items.Add(new ComboBoxItem { Content = Tr("すべて"), Tag = "" });
            var missing = selected.Length > 0 && !available.Contains(selected);
            foreach (var cls in missing ? available.Prepend(selected) : available)
            {
                var name = ClassSelection.Display(cls) + (missing && cls == selected ? Tr("（保存済み・現在のファイルに該当なし）") : "");
                var caption = Text(name); caption.IsTextSelectionEnabled = false;
                var option = new ComboBoxItem { Content = caption, Tag = cls };
                AutomationProperties.SetName(option, name);
                picker.Items.Add(option);
            }
            picker.SelectedItem = picker.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == selected);
            AutomationProperties.SetAutomationId(picker, "analysis-class");
            BindPreferenceSelection(picker, selected,
                () => picker.SelectedItem is ComboBoxItem { Tag: string cls } ? (true, cls) : (false, ""),
                (current, cls) => kind == MaterialKind.Timetable
                    ? current with { TimetableAnalysisClasses = cls.Length == 0 ? [] : [cls] }
                    : current with { ChangeAnalysisClasses = cls.Length == 0 ? [] : [cls] });
            var filters = Panel(SettingsSectionTitle(Tr("確認する範囲")), SettingInput(picker));
            if (missing) filters.Children.Add(ScheduleWarning(Tr("選択したクラスは現在の解析結果にありません。選択は保持しています。")));
            if (kind == MaterialKind.Timetable)
            {
                var weekday = _model.Preferences.TimetableAnalysisWeekday;
                var days = new ComboBox { Header = Tr("曜日"), ItemsSource = new[] { Tr("すべて") }.Concat(Enumerable.Range(1, 5).Select(DateText.Weekday)).ToArray(), SelectedIndex = weekday, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetAutomationId(days, "analysis-weekday");
                BindPreferenceSelection(days, weekday,
                    () => (days.SelectedIndex is >= 0 and <= 5, days.SelectedIndex),
                    (current, value) => current with { TimetableAnalysisWeekday = value });
                filters.Children.Add(SettingInput(days));
                foreach (var lesson in analysis.Timetable?.Lessons.Where(l => (selected.Length == 0 || l.ClassName == selected) && (weekday == 0 || l.Weekday == weekday)) ?? [])
                    rows.Add(AnalysisResultRow(DisplayText.Continuous(lesson.Names.Subject),
                        Trf($"{ClassSelection.Display(lesson.ClassName)} · {DateText.WeekdayName(lesson.Weekday)} · {lesson.Period}限"),
                        () => NormalAnalysisDetail(lesson), LessonNote(DisplayText.Metadata(lesson.Names.Teacher), DisplayText.Metadata(lesson.Names.Room))));
            }
            else
            {
                AddUnresolvedChanges(filters, analysis.UnresolvedChanges, selected);
                rows.AddRange(ChangeResultRows(analysis.Changes ?? [], selected));
            }
            Add(Card(filters));
        }
        else if (analysis.Special is { } special)
            foreach (var lesson in special.Lessons)
                rows.Add(AnalysisResultRow(DisplayText.Continuous(lesson.Names.Subject), Trf($"{DateText.Full(lesson.Date)} · {ClassSelection.Display(lesson.ClassName)} · {lesson.Period}限"),
                    () => SpecialAnalysisDetail(special, lesson), LessonNote(lesson.Names.Teacher, lesson.Names.Room)));
        Add(SettingsSectionTitle(Trf($"読み取った内容 · {rows.Count}件")));
        if (rows.Count > 0) Add(SettingsGroup(rows.ToArray()));
        foreach (var edition in analysis.RetainedChanges ?? [])
        {
            // The kept rows of one edition, limited to the periods that are still waiting for their classes.
            var kept = ChangeRetention.ScheduleRecords([], analysis.UnresolvedChanges, [edition]);
            if (ChangeResultRows(kept, _model.Preferences.ChangeAnalysisClasses.FirstOrDefault() ?? "").ToArray() is not { Length: > 0 } previous) continue;
            Add(SettingsSectionTitle(Trf($"確認待ちの範囲に残した前回結果 · {previous.Length}件")));
            Add(Card(Panel(DataField(Tr("資料"), edition.Provenance.SourceName), DataField(Tr("解析日時"), ChangeTimestamp.Readable(edition.Provenance.ParsedAt)))));
            Add(SettingsGroup(previous));
        }
    }
    /// <summary>One row per workbook row; the detail lists its classes.</summary>
    private IEnumerable<Button> ChangeResultRows(IEnumerable<ScheduleChange> changes, string selected) =>
        ScheduleChange.SourceRowGroups(changes.Where(change => selected.Length == 0 || change.DisplayClassName == selected)).Select(group =>
        {
            var change = group[0];
            return AnalysisResultRow(DisplayText.FullWidthKana(_model.Presentation.Comparison(change).Summary),
                FullDate(change.ChangeDate) + " · " + ClassNames(group.Select(item => item.DisplayClassName)) + " · " + change.DisplayPeriod,
                () => ChangeDetail(change, group.Skip(1).ToArray()), DisplayText.FullWidthKana(change.DisplayedNote));
        });
    private void AddUnresolvedChanges(StackPanel panel, IReadOnlyList<ChangeUnresolvedTargets>? unresolved, string selected)
    {
        var targets = (unresolved ?? []).Where(target => selected.Length == 0 || target.Scope.Includes(selected)).ToArray();
        if (targets.Length == 0) return;
        panel.Children.Add(SettingsSectionTitle(Tr("対象クラスの確認待ち")));
        panel.Children.Add(PendingWarning(targets, "analysis-pending-targets"));
        foreach (var target in targets)
        {
            var fields = new StackPanel { Spacing = 8 };
            if (target.Confirmed.Count > 0) fields.Children.Add(DataField(Tr("確定済みの対象"), ClassNames(target.Confirmed)));
            fields.Children.Add(Text(target.ReadableOriginal));
            panel.Children.Add(new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = target.Summary, Content = fields, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
    }
    private Button AnalysisResultRow(string title, string location, Func<Task> action, string? note = null)
    {
        var button = Button(title + "\n" + location + (string.IsNullOrEmpty(note) ? "" : "\n" + note), action);
        button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(12); button.MinHeight = 64;
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var heading = Text(title.Length == 0 ? Tr("科目の記載なし") : title, 16); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var content = Panel(heading, SettingsDescription(location)); content.Spacing = 6;
        if (!string.IsNullOrEmpty(note)) content.Children.Add(SettingsDescription(note));
        foreach (var text in content.Children.OfType<TextBlock>()) text.IsTextSelectionEnabled = false;
        grid.Children.Add(content);
        var arrow = FluentIcon("chevron-right", 14); arrow.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(arrow, 1); grid.Children.Add(arrow);
        button.Content = grid; return button;
    }
    private static string LessonNote(string teacher, string room) =>
        string.Join(" / ", new[] { teacher, room }.Select(DisplayText.Continuous).Where(value => value.Length > 0));

    private Task SpecialAnalysisDetail(SpecialAnalysis analysis, SpecialLesson lesson)
    {
        var fields = Panel(DataField(Tr("日付"), DateText.Full(lesson.Date)), DataField(Tr("クラス"), ClassSelection.Display(lesson.ClassName)),
            DataField(Tr("時限"), Trf($"{lesson.Period}限")));
        if (analysis.TimeFor(lesson) is { } time) fields.Children.Add(DataField(Tr("時刻"), time.Display));
        fields.Children.Add(DataField(Tr("科目"), DisplayText.Continuous(lesson.Names.Subject)));
        fields.Children.Add(DataField(Tr("教員"), DisplayText.Continuous(lesson.Names.Teacher)));
        fields.Children.Add(DataField(Tr("教室"), DisplayText.Continuous(lesson.Names.Room)));
        return Dialog(Tr("授業詳細"), Panel(Card(fields),
            new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(string.Join("\n", lesson.Lines)) }));
    }
    private Task NormalAnalysisDetail(NormalLesson lesson)
    {
        var names = _model.Mappings?.Apply(lesson.Names, lesson.ClassName) ?? lesson.Names;
        var printed = Identified(new Expander
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("PDFの記載名"),
            Content = Panel(DataField(Tr("科目"), DisplayText.Continuous(lesson.Names.Subject)),
                DataField(Tr("教員"), DisplayText.Continuous(lesson.Names.Teacher)),
                DataField(Tr("教室"), DisplayText.Continuous(lesson.Names.Room)))
        }, "analysis-pdf-names");
        AutomationProperties.SetName(printed, Tr("PDFの記載名"));
        return Dialog(Tr("授業詳細"), Panel(Card(Panel(SettingsSectionTitle(DisplayText.Continuous(names.DetailSubject)), SettingsDescription(Trf($"{ClassSelection.Display(lesson.ClassName)} · {lesson.Period}限")),
            DataField(Tr("教員"), DisplayText.Continuous(names.DetailTeacher)), DataField(Tr("教室"), DisplayText.Continuous(names.DetailRoom)))),
            printed,
            new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(lesson.SourceText) }));
    }
}
