using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private void BuildAnalysis(MaterialKind kind)
    {
        TitleText(Trf($"{AppViewModel.MaterialLabel(kind)}の解析結果"), "page-analysis-" + kind);
        Add(IconButton(Tr("資料の詳細に戻る"), "back", () => OpenPage("material." + kind)));
        var analysis = _model.Materials.GetValueOrDefault(kind)?.Analysis;
        if (analysis is null) { Add(Card(SettingsDescription(Tr("正常な解析結果はまだありません。資料の詳細で取得・解析状況を確認してください。")))); return; }
        Add(Card(Panel(DataField(Tr("解析した資料"), analysis.SourceName))));
        var rows = new List<UIElement>();
        if (kind is MaterialKind.Timetable or MaterialKind.Changes)
        {
            var selected = (kind == MaterialKind.Timetable ? _model.Preferences.TimetableAnalysisClasses : _model.Preferences.ChangeAnalysisClasses).FirstOrDefault() ?? "";
            var available = kind == MaterialKind.Timetable ? analysis.Timetable?.Lessons.Select(l => l.ClassName).Distinct().Order().ToArray() ?? []
                : (analysis.ScheduleChanges ?? []).Select(c => c.DisplayClassName)
                    .Concat(ClassSelection.Candidates.Where(cls => analysis.UnresolvedChanges?.Any(target => target.Scope.Includes(cls)) == true)).Distinct().Order().ToArray();
            var picker = new ComboBox { Header = Tr("クラス"), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
            picker.Items.Add(new ComboBoxItem { Content = Tr("すべて"), Tag = "" });
            foreach (var cls in available.Concat(selected.Length == 0 ? [] : new[] { selected }).Distinct().Order())
                picker.Items.Add(new ComboBoxItem { Content = ClassSelection.Display(cls) + (!available.Contains(cls) ? Tr("（現在の資料に該当なし）") : ""), Tag = cls });
            picker.SelectedItem = picker.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == selected);
            AutomationProperties.SetAutomationId(picker, "analysis-class");
            BindPreferenceSelection(picker, selected,
                () => picker.SelectedItem is ComboBoxItem { Tag: string cls } ? (true, cls) : (false, ""),
                (current, cls) => kind == MaterialKind.Timetable
                    ? current with { TimetableAnalysisClasses = cls.Length == 0 ? [] : [cls] }
                    : current with { ChangeAnalysisClasses = cls.Length == 0 ? [] : [cls] });
            var filters = Panel(SettingsSectionTitle(Tr("確認する範囲")), SettingInput(picker));
            if (selected.Length > 0 && !available.Contains(selected)) filters.Children.Add(SettingsDescription(Tr("選択したクラスは現在の解析結果にありません。選択は保持しています。")));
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
                        () => NormalAnalysisDetail(lesson), string.Join(" · ", new[] { DisplayText.Continuous(lesson.Names.Teacher), DisplayText.Continuous(lesson.Names.Room) }.Where(value => value.Length > 0))));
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
                    () => SpecialAnalysisDetail(special, lesson), string.Join(" · ", lesson.Lines)));
        Add(SettingsSectionTitle(Trf($"読み取った内容 · {rows.Count}件")));
        if (rows.Count == 0) Add(Card(SettingsDescription(Tr("該当する項目はありません。確認するクラスや曜日を変更してください。"))));
        else Add(SettingsGroup(rows.ToArray()));
        foreach (var edition in analysis.RetainedChanges ?? [])
        {
            // The kept rows of one edition, limited to the periods that are still waiting for their classes.
            var kept = ChangeRetention.ScheduleRecords([], analysis.UnresolvedChanges, [edition]);
            if (ChangeResultRows(kept, _model.Preferences.ChangeAnalysisClasses.FirstOrDefault() ?? "").ToArray() is not { Length: > 0 } previous) continue;
            Add(SettingsSectionTitle(Trf($"確認待ちの範囲に残した前回結果 · {previous.Length}件")));
            Add(Card(Panel(DataField(Tr("資料"), edition.Provenance.SourceName), DataField(Tr("解析日時"), ChangeTimestamp.Readable(edition.Provenance.ParsedAt)))));
            Add(SettingsGroup(previous));
        }
        Add(TechnicalDetails(DataField(Tr("解析版"), analysis.ParserVersion.ToString())));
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
    private Task SpecialAnalysisDetail(SpecialAnalysis analysis, SpecialLesson lesson) => Dialog(Tr("特別時間割の授業詳細"), Panel(
        Card(Panel(SettingsSectionTitle(DisplayText.Continuous(lesson.Names.Subject)), SettingsDescription(Trf($"{DateText.Full(lesson.Date)} · {ClassSelection.Display(lesson.ClassName)} · {lesson.Period}限")),
            DataField(Tr("時刻"), analysis.TimeFor(lesson)?.Display ?? Tr("未確認")), DataField(Tr("教員"), DisplayText.Continuous(lesson.Names.Teacher)), DataField(Tr("教室"), DisplayText.Continuous(lesson.Names.Room)))),
        new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(string.Join("\n", lesson.Lines)) }));
    private Task NormalAnalysisDetail(NormalLesson lesson)
    {
        var names = _model.Mappings?.Apply(lesson.Names, lesson.ClassName) ?? lesson.Names;
        return Dialog(Tr("授業詳細"), Panel(Card(Panel(SettingsSectionTitle(DisplayText.Continuous(names.DetailSubject)), SettingsDescription(Trf($"{ClassSelection.Display(lesson.ClassName)} · {lesson.Period}限")),
            DataField(Tr("教員"), DisplayText.Continuous(names.DetailTeacher)), DataField(Tr("教室"), DisplayText.Continuous(names.DetailRoom)))),
            new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("PDFの記載名"), Content = Text(lesson.Names.Subject + "\n" + lesson.Names.Teacher + "\n" + lesson.Names.Room) },
            new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元のセルの記載"), Content = Text(lesson.SourceText) }));
    }
}
