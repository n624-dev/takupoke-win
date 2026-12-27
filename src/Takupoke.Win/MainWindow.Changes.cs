using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Takupoke.Core;

namespace Takupoke.Win;

/// <summary>The list and the details of the timetable changes.</summary>
public sealed partial class MainWindow
{
    private static string FullDate(string date) => SchoolDate.TryParse(date, out var day) ? DateText.Full(day) : Tr("月日を確認");
    private static string ClassNames(IEnumerable<string> classes) => string.Join(Tr("・"), classes.Select(ClassSelection.Display));

    /// <summary>Classes that have a change, or may get one from a 「全」 row that is still waiting for its classes.</summary>
    private IEnumerable<string> ChangeClassNames() => (_model.Data.Changes ?? []).Select(change => change.DisplayClassName)
        .Concat(ClassSelection.Candidates.Where(cls => _model.Data.PendingChanges?.Any(target => target.Scope.Includes(cls)) == true)).Distinct();

    private TextBlock PendingWarning(IEnumerable<ChangeUnresolvedTargets> targets, string id)
    {
        var warning = Text(ChangeUnresolvedTargets.Message(targets)); warning.Foreground = WarningBrush;
        AutomationProperties.SetAutomationId(warning, id); return warning;
    }
    private void AddWeekWarnings(DateOnly start)
    {
        var classes = _model.Preferences.SelectedClasses;
        var dates = Enumerable.Range(0, 7).Select(start.AddDays).ToArray();
        var warnings = Panel();
        var count = 0;
        string Days(IEnumerable<DateOnly> days) => string.Join(Tr("、"), days.Select(DateText.MonthDay));
        void Warn(string message, string? scope = null)
        {
            warnings.Children.Add(ScheduleWarning(message)); count++;
            if (!string.IsNullOrEmpty(scope)) warnings.Children.Add(SettingsDescription(scope));
        }
        var kinds = new HashSet<MaterialKind>();
        foreach (var (kind, message) in ScheduleFailures()) { Warn(message); kinds.Add(kind); }
        if (_model.ScheduleReadFailed) Warn(Tr("データを読み込めませんでした。"));
        if (_model.ScheduleReadFailed || _model.Materials.Values.Any(snapshot => snapshot.Damaged))
            warnings.Children.Add(OperationButton(Tr("再読み込み"), _model.RetryScheduleReadAsync, "week-reload-materials"));
        var issues = from day in _model.Engine.DisplayedDays(start, classes)
                     from cls in classes
                     from issue in _model.Engine.MissingDocuments(day, cls)
                     group day by (issue.Kind, issue.Message, Class: cls);
        foreach (var issue in issues)
        {
            Warn(issue.Key.Message, ClassSelection.Display(issue.Key.Class) + " · " + Days(issue));
            kinds.Add(issue.Key.Kind);
        }
        var beforeEvents = count;
        foreach (var year in dates.GroupBy(day => day.SchoolYear()))
            foreach (var message in _model.ScheduleEventWarnings([year.Key])) Warn(message, Days(year));
        foreach (var day in dates)
            if (_model.Engine.Plan(day).WeekdayOverrideWarning is { } message) Warn(message, DateText.MonthDay(day));
        var missing = dates.Where(day => !_model.SavedEventYears.Contains(day.SchoolYear()) && !_model.EventReadFailed(day.SchoolYear())).ToArray();
        if (missing.Length > 0) Warn(Tr("学校行事は未取得です。"), Days(missing));
        if (count > beforeEvents) warnings.Children.Add(SettingsRow(Tr("学校行事を確認"), () => OpenPage("events"), "missing-events", icon: "calendar"));
        if (dates.Any(day => _model.EventReadFailed(day.SchoolYear())))
            warnings.Children.Add(OperationButton(Tr("学校行事を再読み込み"), _model.RetryScheduleReadAsync, "week-reload-events"));
        if (_model.Preferences.IncludesChanges)
        {
            if (_model.Data.Changes is null && kinds.Add(MaterialKind.Changes)) Warn(Tr("時間割変更の解析結果がありません。"));
            var days = dates.Select(day => (Day: day, Targets: _model.Engine.PendingTargets(classes, day)))
                .Where(item => item.Targets.Count > 0).ToArray();
            if (days.Length > 0)
            {
                count++; kinds.Add(MaterialKind.Changes);
                warnings.Children.Add(PendingWarning(days.SelectMany(item => item.Targets), "week-change-pending-targets"));
                warnings.Children.Add(SettingsDescription(string.Join(Tr("、"), days.Select(item => Trf($"{DateText.MonthDay(item.Day)}（{ClassNames(classes.Where(cls => item.Targets.Any(target => target.Scope.Includes(cls))))}）")))));
            }
        }
        if (count == 0) return;
        foreach (var kind in kinds) warnings.Children.Add(MaterialLink(kind, kind == MaterialKind.Changes ? "missing-changes" : null));
        if (kinds.Count > 0)
            warnings.Children.Add(IconButton(Tr("取得・解析の状況を確認"), "document", () => OpenPage("materials"), "schedule-material-warnings"));
        AddWarningSummary(warnings, Trf($"時間割の警告 {count}件"));
    }

    /// <summary>One heading per date; the rows below it do not repeat the date. Returns the number of rows.</summary>
    private int AddChangeRows(StackPanel list, IReadOnlySet<string> classes, DateOnly weekStart)
    {
        var range = _model.Preferences.ChangeRange;
        var pending = _model.Engine.PendingTargets(classes, range, _model.Today, weekStart);
        // The week above already shows the same warning.
        if (pending.Count > 0 && (!_model.Preferences.IncludesChanges || range != ChangeRange.Week || !classes.SetEquals(_model.Preferences.SelectedClasses)))
            list.Children.Add(PendingWarning(pending, "change-list-pending-targets"));
        var rows = _model.Presentation.ChangeRows(_model.Engine.Changes(classes, range, _model.Today, weekStart));
        if (classes.Count == 0) list.Children.Add(SettingsDescription(Tr("対象クラスを選んでください。")));
        else if (rows.Count == 0 && pending.Count == 0 && _model.Data.Changes is not null) list.Children.Add(SettingsDescription(Tr("この範囲の時間割変更はありません。")));
        var index = 0;
        foreach (var day in rows.GroupBy(row => row.Change.ChangeDate).OrderBy(day => day.Key, StringComparer.Ordinal))
        {
            var heading = Text(FullDate(day.Key), 16); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
            AutomationProperties.SetAutomationId(heading, "change-list-date-" + day.Key);
            list.Children.Add(heading);
            foreach (var row in day) list.Children.Add(ChangeListButton(row, index++, classes));
        }
        return rows.Count;
    }

    private Button ChangeListButton(ChangeListRow row, int index, IReadOnlyCollection<string> classes)
    {
        var change = row.Change;
        var place = ClassNames(row.Group.Select(item => item.DisplayClassName)) + " · " + (change.Period.Length == 0 ? Tr("時限未記載") : change.DisplayPeriod);
        var summary = Text("", 16);
        for (var position = 0; position < row.Parts.Count; position++)
        {
            var part = row.Parts[position];
            summary.Inlines.Add(new Run
            {
                Text = DisplayText.FullWidthKana(part.Text) + (position + 1 < row.Parts.Count ? part.Separator : ""),
                FontWeight = part.Emphasized ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal
            });
        }
        var notes = new List<string>();
        if (change.RetainedFrom is not null) notes.Add(Tr("前回結果・対象クラス確認待ち"));
        if (change.DetailPeriods is null) notes.Add(Tr("時間割・ホームに未反映"));
        notes.AddRange(row.Notes.Select(DisplayText.FullWidthKana));
        var content = Panel([SettingsDescription(place), summary, .. notes.Select(SettingsDescription)]); content.Spacing = 6;
        foreach (var text in content.Children.OfType<TextBlock>()) text.IsTextSelectionEnabled = false;
        var description = string.Join(Tr("、"), new[] { FullDate(change.ChangeDate), place, DisplayText.FullWidthKana(ChangeSummaryPart.Join(row.Parts)) }.Concat(notes));
        var button = WeekDetailButton(description, new("timetable-change-" + index, description + change.CanonicalText,
            Tr("時間割変更"), () => ChangeDetails(change, row.Group.Skip(1).ToArray(), classes)));
        AutomationProperties.SetName(button, description);
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var arrow = FluentIcon("chevron-right", 18); arrow.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(arrow, 1);
        grid.Children.Add(content); grid.Children.Add(arrow);
        button.Content = grid; button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(16, 12, 16, 12); button.MinHeight = 64;
        return button;
    }

    private Task ChangeDetail(ScheduleChange change) => ChangeDetail(change, []);
    private Task ChangeDetail(ScheduleChange change, IReadOnlyList<ScheduleChange> others) =>
        Dialog(Tr("時間割変更"), ChangeDetails(change, others));
    /// <param name="others">The same workbook row for the other classes shown in one list row or card.</param>
    /// <param name="classes">The classes of the list; the classes of the timetable when it was opened from a card.</param>
    private StackPanel ChangeDetails(ScheduleChange change, IReadOnlyList<ScheduleChange> others, IReadOnlyCollection<string>? classes = null)
    {
        var panel = Panel(ChangeOverview(change));
        if (others.Count > 0)
        {
            var shared = Panel(SettingsSectionTitle(Tr("共通の変更の適用先")), Text(ClassNames(others.Prepend(change).Select(item => item.DisplayClassName))));
            // The lesson that a change replaces can differ between the classes.
            foreach (var other in others)
                shared.Children.Add(new Expander { Header = Trf($"{ClassSelection.Display(other.DisplayClassName)}の適用内容"), HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = Panel([.. ComparisonSections(other)]) });
            panel.Children.Add(Card(shared));
        }
        foreach (var section in ComparisonSections(change)) panel.Children.Add(section);
        if (change.Reason is not null || change.DisplayedNote.Length > 0)
        {
            var notes = Panel(SettingsSectionTitle(Tr("変更理由・備考")));
            if (change.Reason is { } reason)
            {
                notes.Children.Add(ScheduleDetailRow(Tr("変更理由"), reason));
                notes.Children.Add(SettingsDescription(change.PersonalReason ? Tr("個人修正") : change.ReasonSource is { } source ? Trf($"元の資料の「{source}」") : Tr("元の資料")));
            }
            if (change.DisplayedNote.Length > 0) notes.Children.Add(ScheduleDetailRow(Tr("備考"), DisplayText.FullWidthKana(change.DisplayedNote)));
            panel.Children.Add(Card(notes));
        }
        if (ChangeUpdates(change) is { } updates) panel.Children.Add(updates);
        var original = new StackPanel { Spacing = 8 };
        if (change.BeforeSubject.Length > 0) original.Children.Add(ScheduleDetailRow(Tr("変更前"), change.BeforeSubject));
        if (change.AfterSubject.Length > 0) original.Children.Add(ScheduleDetailRow(Tr("変更後"), change.AfterSubject));
        if (change.RawText.Length > 0) original.Children.Add(Text(change.OriginalForDisplay));
        panel.Children.Add(new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("元の記載"), Content = original, HorizontalAlignment = HorizontalAlignment.Stretch });
        if (RelatedChanges(change, classes ?? _model.Preferences.SelectedClasses) is { } related) panel.Children.Add(related);
        return panel;
    }

    private Border ChangeOverview(ScheduleChange change)
    {
        var overview = Panel(SettingsSectionTitle(Tr("変更内容")), Text(change.Heading, 22));
        void Warn(string message) { var warning = Text(message); warning.Foreground = WarningBrush; overview.Children.Add(warning); }
        if (change.RetainedFrom is not null) Warn(Tr("現在の変更表で対象を確認中です。この変更は前回の確定済み結果です。"));
        overview.Children.Add(ScheduleDetailRow(Tr("日付"), FullDate(change.ChangeDate)));
        overview.Children.Add(ScheduleDetailRow(Tr("クラス"), ClassSelection.Display(change.DisplayClassName)));
        AddTargetFields(overview, change);
        overview.Children.Add(ScheduleDetailRow(Tr("時限"), change.DisplayPeriod));
        if (change.DetailPeriods is null) Warn(Tr("対象時限を特定できないため、時間割とホームには反映していません。"));
        var times = _model.Engine.ChangeTimes(change);
        if (times.Any(time => time is not null)) overview.Children.Add(ScheduleDetailRow(Tr("時刻"), string.Join(" / ", times.Select(time => time?.Display ?? Tr("時刻未確認")))));
        if (change.PersonallyEdited) overview.Children.Add(SettingsDescription(Tr("個人修正を反映")));
        return Card(overview);
    }
    private static void AddTargetFields(StackPanel panel, ScheduleChange change)
    {
        if (change.AllTargets is { } all)
        {
            panel.Children.Add(DataField(all.Pending is null ? Tr("「全」の対象") : Tr("「全」の確定済み対象"), ClassNames(all.Classes)));
            if (all.Pending is { } pending) panel.Children.Add(DataField(Tr("確認待ち"), pending.Label));
        }
        else if (change.ExplicitTargets is { } targets) panel.Children.Add(DataField(Tr("元のファイルの行の対象クラス"), ClassNames(targets)));
    }

    private static string ShownValue(string value) => value.Length == 0 ? Tr("記載なし") : DisplayText.FullWidthKana(value);
    private static string FieldId(ChangeField field) => "change-detail-" + field.ToString().ToLowerInvariant();
    private IEnumerable<UIElement> ComparisonSections(ScheduleChange change)
    {
        var groups = _model.Presentation.Comparison(change).Groups;
        foreach (var group in groups)
        {
            var numbers = string.Join(Tr("・"), group.Periods);
            StackPanel Section(string heading) => Panel(SettingsSectionTitle(groups.Count > 1 ? Trf($"{numbers}限　{heading}") : heading));
            var section = Section(change.IsRoomChange ? Tr("対象の授業") : change.Heading);
            void Value(ChangePair pair, string value, bool inferred)
            {
                if (value.Length == 0) return;
                section.Children.Add(ScheduleDetailRow(pair.Title, DisplayText.FullWidthKana(value)));
                if (inferred && pair.Source is { } source) section.Children.Add(SettingsDescription(Trf($"{source}から補完")));
            }
            switch (change.Kind)
            {
                case ChangeKindValue.RoomChange:
                    foreach (var pair in group.Pairs.Where(pair => pair.Field != ChangeField.Room))
                        Value(pair, pair.After.Length == 0 ? pair.Before : pair.After, pair.After == pair.Before);
                    if (group.Pairs.Single(pair => pair.Field == ChangeField.Room).After is { Length: > 0 } room)
                    {
                        var row = ScheduleDetailRow(Tr("変更後の教室"), DisplayText.FullWidthKana(room));
                        ((TextBlock)row.Children[1]).FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                        AutomationProperties.SetAutomationId(row.Children[1], FieldId(ChangeField.Room)); section.Children.Add(row);
                    }
                    break;
                case ChangeKindValue.Unclassified:
                    foreach (var pair in group.Pairs) Value(pair, pair.After.Length == 0 ? pair.Before : pair.After, false);
                    break;
                case ChangeKindValue.Makeup:
                    foreach (var pair in group.Pairs) Value(pair, pair.After, false);
                    break;
                case ChangeKindValue.Cancellation:
                    foreach (var pair in group.Pairs) Value(pair, pair.Before.Length == 0 && pair.Field != ChangeField.Subject ? pair.After : pair.Before, true);
                    break;
                default:
                    section = Section(Tr("変更した項目"));
                    foreach (var pair in group.Pairs.Where(pair => pair.Changed)) section.Children.Add(ChangedField(pair));
                    var remaining = Section(Tr("その他の授業情報"));
                    // Items written nowhere are not listed as blanks.
                    foreach (var pair in group.Pairs.Where(pair => !pair.Changed && pair.Before.Length + pair.After.Length > 0)) remaining.Children.Add(ChangedField(pair));
                    if (section.Children.Count > 1) yield return Card(section);
                    section = remaining;
                    break;
            }
            if (section.Children.Count > 1) yield return Card(section);
            if (group.Unresolved.Count == 0) continue;
            var candidates = Panel(SettingsSectionTitle(Tr("変更前の候補")));
            foreach (var candidate in group.Unresolved)
            {
                candidates.Children.Add(SettingsDescription(Trf($"{numbers}限　{candidate.Source}")));
                candidates.Children.Add(Text(string.Join(Tr("　"), new[] { candidate.Names.DetailSubject, candidate.Names.DetailTeacher, candidate.Names.DetailRoom }.Where(value => value.Length > 0))));
            }
            yield return Card(candidates);
        }
    }
    private static StackPanel ChangedField(ChangePair pair)
    {
        var (before, after) = (ShownValue(pair.Before), ShownValue(pair.After));
        var field = new StackPanel { Spacing = 4 };
        if (pair.Before == pair.After) field.Children.Add(ScheduleDetailRow(pair.Title, before));
        else
        {
            var title = Text(pair.Title, 16); title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; field.Children.Add(title);
            var columns = new Grid { ColumnSpacing = 16 };
            var values = new[] { (Tr("変更前"), before, false), (Tr("変更後"), after, pair.Changed) };
            for (var column = 0; column < values.Length; column++)
            {
                columns.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                var (label, value, emphasized) = values[column];
                var text = Text(value); if (emphasized) text.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                var cell = new StackPanel { Spacing = 2, Children = { SettingsDescription(label), text } };
                Grid.SetColumn(cell, column); columns.Children.Add(cell);
            }
            field.Children.Add(columns);
        }
        if (pair.Source is { } source) field.Children.Add(SettingsDescription(Trf($"変更前は{source}から補完")));
        AutomationProperties.SetAutomationId(field, FieldId(pair.Field));
        AutomationProperties.SetName(field, pair.Before == pair.After ? Trf($"{pair.Title}、{before}") : Trf($"{pair.Title}、変更前、{before}、変更後、{after}"));
        return field;
    }

    private Border? ChangeUpdates(ScheduleChange change)
    {
        var updates = Panel(SettingsSectionTitle(Tr("更新情報")));
        void Field(string label, string value) => updates.Children.Add(DataField(label, value));
        if (change.Updated is { } updated)
        {
            Field(updated.HasTime ? Tr("この変更の更新日時") : Tr("この変更の更新日"), ChangeTimestamp.Readable(updated.Display));
            updates.Children.Add(SettingsDescription(change.PersonalUpdate ? Tr("個人修正") : Tr("元の資料")));
        }
        if (change.RetainedFrom is { } previous)
        {
            Field(Tr("前回結果の資料"), previous.SourceName);
            Field(Tr("前回結果の解析日時"), ChangeTimestamp.Readable(previous.ParsedAt));
            if (previous.SourceModifiedAt is { } modified) Field(Tr("前回結果の元ファイル更新日時"), ChangeTimestamp.Readable(modified));
        }
        else if (_model.Materials.GetValueOrDefault(MaterialKind.Changes)?.Analysis is { } analysis)
        {
            if (analysis.SourceModifiedAt is { } modified) Field(Tr("元ファイルの更新日時"), ChangeTimestamp.Readable(modified));
            Field(Tr("端末での解析日時"), ChangeTimestamp.Readable(analysis.ParsedAt));
        }
        return updates.Children.Count > 1 ? Card(updates) : null;
    }

    private Border? RelatedChanges(ScheduleChange change, IReadOnlyCollection<string> classes)
    {
        // The list also opens changes while the timetable hides them.
        var related = _model.HomeEngine.RelatedChanges(change, classes);
        if (related.Count == 0) return null;
        var section = Panel(SettingsSectionTitle(Tr("同じ時限のほかの変更")));
        foreach (var other in related)
        {
            var names = _model.Presentation.ChangeNames(other);
            var heading = Text(other.Heading, 16); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            section.Children.Add(heading);
            if (other.RetainedFrom is { } previous)
            {
                section.Children.Add(SettingsDescription(Tr("前回結果・参考")));
                section.Children.Add(SettingsDescription(previous.SourceName + Tr("・") + ChangeTimestamp.Readable(previous.ParsedAt)));
            }
            if (other.DisplayClassName != change.DisplayClassName) section.Children.Add(SettingsDescription(ClassSelection.Display(other.DisplayClassName)));
            section.Children.Add(Text(Trf($"時限：{other.DisplayPeriod}")));
            if (names.Before.DetailSubject.Length > 0) section.Children.Add(Text(Trf($"変更前：{DisplayText.FullWidthKana(names.Before.DetailSubject)}")));
            if (names.After.DetailSubject.Length > 0) section.Children.Add(Text(Trf($"変更後：{DisplayText.FullWidthKana(names.After.DetailSubject)}")));
            if (other.RawText.Length > 0) section.Children.Add(SettingsDescription(Trf($"元の記載：{other.OriginalForDisplay}")));
        }
        return Card(section);
    }
}
