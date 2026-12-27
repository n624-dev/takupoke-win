using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;

namespace Takupoke.Win;

/// <summary>Reviews and corrects the selected workbook. One dialog shows all of its pages, because Windows allows no second dialog above it.</summary>
public sealed partial class MainWindow
{
    private async Task EditChanges()
    {
        ChangeEditorSession session;
        try { session = await _model.OpenChangeEditorAsync(); }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is ChangeParseException or InvalidDataException) { await Message(Tr("内容を確認・修正"), Tr(error.Message)); return; }
        using var editor = new ChangeEditor(this, session);
        await editor.ShowAsync();
    }

    private sealed partial class ChangeEditor(MainWindow window, ChangeEditorSession session) : IDisposable
    {
        private const int RowsPerPage = 100;
        private readonly long _epoch = window._model.PrivateEpoch;
        private readonly Border _host = new();
        private readonly CancellationTokenSource _closed = new();
        private readonly Stack<Func<UIElement>> _pages = [];
        private ChangeEditorSession _session = session;
        private ChangeEditorDraft _draft = new(session.Review, session.SchoolYear);
        private ContentDialog? _dialog;
        private CancellationTokenSource? _verification;
        private Action? _verified;
        private string? _failure;
        private bool _saving, _confirming, _leaving, _layoutOpen, _marking;

        private bool Available => _epoch == window._model.PrivateEpoch && !window._model.Locked && !_closed.IsCancellationRequested;
        public void Dispose() { _verification?.Cancel(); _closed.Cancel(); _closed.Dispose(); }

        public Task ShowAsync() => window.Dialog(Tr("内容を確認・修正"), _host, Tr("反映する"), Tr("閉じる"), dialog =>
        {
            _dialog = dialog; dialog.DefaultButton = ContentDialogButton.None;
            dialog.Resources["ContentDialogMaxWidth"] = 860d;
            _host.Width = Math.Clamp(window.RootGrid.ActualWidth - 120, 300, 760);
            dialog.PrimaryButtonClick += async (_, args) => { args.Cancel = true; await PrimaryAsync(); };
            dialog.Closing += (_, args) =>
            {
                // Losing the data's permission always closes the dialog; only the user's own closing asks first.
                if (!Available || _leaving) return;
                if (_saving) args.Cancel = true;
                else if (_draft.Changed) { args.Cancel = true; Open(LeavePage); }
            };
            Open(OverviewPage); Verify();
        });

        private void Open(Func<UIElement> page) { if (_saving) return; if (_pages.Count == 0 || _pages.Peek() != page) _pages.Push(page); Render(top: true); }
        private void Back() { if (_saving) return; if (_pages.Count > 1) _pages.Pop(); Render(top: true); }
        private void Render(bool top = false)
        {
            if (!Available || _saving || _pages.Count == 0) return;
            _verified = null; _confirming = _pages.Peek() == ConfirmPage;
            var page = _pages.Peek()(); var content = Panel();
            if (_pages.Count > 1) content.Children.Add(Link(Tr("戻る"), () => Back(), "change-editor-back"));
            if (_failure is not null) content.Children.Add(Warning(_failure, "change-review-operation-warning"));
            content.Children.Add(page);
            window.RegisterPopupTree(content); _host.Child = content;
            UpdatePrimary();
            if (top) window.DispatcherQueue.TryEnqueue(() => { if (_host.Child == content) content.StartBringIntoView(new() { AnimationDesired = false, VerticalAlignmentRatio = 0 }); });
        }
        private void UpdatePrimary()
        {
            if (_dialog is null) return;
            _dialog.PrimaryButtonText = Tr("反映する");
            _dialog.IsPrimaryButtonEnabled = _draft.CanApply && !_saving && !window._model.Busy;
        }

        /// <summary>Rechecks the workbook in the background; typing first gets a moment to finish.</summary>
        private void Verify(int delay = 0)
        {
            _verification?.Cancel();
            var source = _verification = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
            UpdatePrimary(); _ = RunAsync();
            async Task RunAsync()
            {
                try
                {
                    if (delay > 0) await Task.Delay(delay, source.Token);
                    if (!await _draft.VerifyAsync(source.Token) || !Available) return;
                    // A page with input fields updates itself, so that the fields keep the focus.
                    if (_verified is { } update) update(); else Render();
                    UpdatePrimary();
                }
                catch (OperationCanceledException) { }
                finally { if (ReferenceEquals(_verification, source)) _verification = null; source.Dispose(); }
            }
        }

        private Button Link(string label, Action action, string id, bool enabled = true)
        { var button = window.Button(label, () => { action(); return Task.CompletedTask; }, id); button.IsEnabled = enabled; return button; }
        private Button Row(string id, Action action, string title, params string?[] details)
        {
            var lines = details.OfType<string>().Where(line => line.Length > 0).ToArray();
            var button = Link(string.Join(Tr("、"), lines.Prepend(title)), action, id);
            var content = Panel([Text(title, 16), .. lines.Select(SettingsDescription)]); content.Spacing = 4;
            foreach (var text in content.Children.OfType<TextBlock>()) text.IsTextSelectionEnabled = false;
            button.Content = content; button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Left;
            return button;
        }
        private TextBlock Warning(string message, string? id = null)
        {
            var warning = Text(message); warning.Foreground = window.WarningBrush;
            if (id is not null) AutomationProperties.SetAutomationId(warning, id);
            return warning;
        }
        private static TextBlock Heading(string title)
        { var heading = Text(title, 20); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2); return heading; }

        private StackPanel OverviewPage()
        {
            var pending = _draft.PendingRows; var status = Panel();
            if (window._model.Materials.GetValueOrDefault(MaterialKind.Changes)?.Analysis is { } analysis)
                status.Children.Add(Text(!analysis.IsPartial ? Tr("前回の正常結果を表示中です。") : analysis.Changes is { Count: > 0 } ? Tr("確認できた範囲は反映済みです。") : Tr("対象クラスを確認中です。")));
            status.Children.Add(Text(Tr("修正は「反映する」を押すまで時間割に反映されません。")));
            if (_draft.Verification is null) status.Children.Add(Text(Tr("内容を確認しています⋯")));
            if (pending.Count > 0)
            {
                var count = Text(Trf($"あと{pending.Count}行の確認が必要です。"), 16); count.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                AutomationProperties.SetAutomationId(count, "change-pending-row-count"); status.Children.Add(count);
            }
            if (_draft.Verification?.Error is { } error) status.Children.Add(Warning(Tr(error)));
            if (_draft.RequiresLayoutConfirmation) status.Children.Add(Warning(Tr("対象シートと見出しを確認してください。")));
            var page = Panel(status, LayoutSection());
            if (pending.Count > 0)
            {
                var section = Panel(SettingsSectionTitle(Trf($"確認が必要な行（{pending.Count}行）")));
                foreach (var group in _draft.Verification?.Groups ?? []) section.Children.Add(GroupLink(group, "change-group-"));
                section.Children.Add(Rows(_draft.SeparateConflicts, RowLink));
                page.Children.Add(Card(section));
            }
            if (_draft.Verification?.Suggestions is { } suggestions)
                page.Children.Add(Card(Panel(SettingsSectionTitle(Tr("日付から補完できる項目")),
                    Link(Trf($"空欄の曜日（{suggestions.Rows.Count}行）"), () => OpenGroup(suggestions), "change-suggestions"))));
            var pages = Panel();
            if (_draft.EditedRows is { Count: > 0 } edited) pages.Children.Add(Link(Trf($"修正済み（{edited.Count}行）"), () => Open(EditedPage), "change-edited-rows"));
            pages.Children.Add(Link(Tr("すべての行"), () => Open(AllRowsPage), "change-all-rows"));
            pages.Children.Add(Link(Tr("時間割のプレビュー"), OpenPreview, "change-preview", !_draft.RequiresLayoutConfirmation));
            page.Children.Add(Card(pages));
            if (_draft.Previous.Count > 0)
            {
                var section = Panel(SettingsSectionTitle(Tr("更新前の個人修正")));
                section.Children.Add(Paged(_draft.Previous, entry =>
                {
                    var details = PriorEdit(entry);
                    details.Children.Insert(0, Text(string.Join(Tr(" ・ "), Enumerable.Range(0, entry.Original.Values.Count).Where(column => entry.Original.Values[column].Length > 0)
                        .Select(column => entry.DisplayValue(column, edited: false)))));
                    details.Children.Add(Link(Tr("この履歴を削除"), () => { _draft.RemovePrevious(entry); Render(); Verify(); }, "change-remove-previous-" + entry.Row));
                    return Fold(Trf($"以前の{entry.Row}行目"), details);
                }));
                page.Children.Add(Card(section));
            }
            return page;
        }
        private static Expander Fold(string header, UIElement content) => new()
        { Header = header, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private static StackPanel PriorEdit(ChangeEditEntry entry)
        {
            var details = Panel();
            if (entry.Edit.Excluded) details.Children.Add(Text(Tr("除外")));
            if (entry.Edit.DeriveWeekday) details.Children.Add(Text(Tr("曜日を日付から補完")));
            foreach (var column in entry.Edit.Values.Keys.Order())
                details.Children.Add(DataField(entry.ValueLabels.GetValueOrDefault(column) ?? Trf($"列{column + 1}"), entry.DisplayValue(column, edited: true)));
            return details;
        }

        private Expander LayoutSection()
        {
            var table = _draft.Table; var content = Panel();
            if (_draft.Sheets.Count > 1)
            {
                var sheets = new ComboBox { Header = Tr("対象シート"), ItemsSource = _draft.Sheets, SelectedItem = table.Sheet, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetAutomationId(sheets, "change-sheet");
                sheets.SelectionChanged += (_, _) => { if (sheets.SelectedItem is string name && name != _draft.Table.Sheet) _ = ReopenAsync(name, null); };
                content.Children.Add(sheets);
            }
            else content.Children.Add(DataField(Tr("シート"), table.Sheet));
            var number = new TextBox { Header = Tr("見出しの行番号"), Text = _draft.Layout.HeaderRow.ToString(System.Globalization.CultureInfo.InvariantCulture), MaxLength = 5 };
            AutomationProperties.SetAutomationId(number, "change-header-row");
            content.Children.Add(number);
            content.Children.Add(Link(Tr("指定した行を見出しにする"), () =>
            {
                if (int.TryParse(ChangeNormalizer.Text(number.Text), out var row)) _ = ReopenAsync(_draft.Table.Sheet, row);
                else { _failure = Tr("見出しの行番号を数字で入力してください。"); Render(); }
            }, "change-use-header-row"));
            for (var index = 0; index < table.Headers.Count; index++)
            {
                var column = index; var original = column < _draft.Layout.Original.Count ? _draft.Layout.Original[column] : "";
                content.Children.Add(Input(original.Length == 0 ? Trf($"列{column + 1}の項目名") : Trf($"列{column + 1}（{original}）"), table.Headers[column], "change-header-" + column,
                    value => { _draft.SetHeader(column, value); Verify(300); }));
            }
            if (_draft.RequiresLayoutConfirmation)
                content.Children.Add(Link(Tr("このシートと見出しを使う"), () => { _draft.ConfirmLayout(); Render(); Verify(); }, "change-confirm-layout"));
            var section = Fold(Tr("シート・見出しの設定"), content); AutomationProperties.SetAutomationId(section, "change-layout");
            section.IsExpanded = _layoutOpen || _draft.RequiresLayoutConfirmation;
            section.Expanding += (_, _) => _layoutOpen = true; section.Collapsed += (_, _) => _layoutOpen = false;
            // Column names are typed here: the check only refreshes the page once no field of it is in use.
            _verified = () => { if (!HasInputFocus(content)) Render(); };
            return section;
        }
        private bool HasInputFocus(StackPanel content) => window.RootGrid.XamlRoot is { } root
            && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is TextBox box && content.Children.Contains(box);
        private static TextBox Input(string header, string value, string id, Action<string> changed)
        {
            var box = new TextBox { Header = header, Text = value, HorizontalAlignment = HorizontalAlignment.Stretch }; var last = value;
            AutomationProperties.SetAutomationId(box, id);
            // The first event can report the initial text, which is not an input.
            box.TextChanged += (_, _) => { if (box.Text == last) return; last = box.Text; changed(last); };
            return box;
        }

        private async Task ReopenAsync(string sheet, int? headerRow)
        {
            var opened = _draft;
            var current = opened.BeginReload();
            bool CanReplace() => Available && !_saving && _draft == opened && current();
            try
            {
                if (sheet == _draft.Table.Sheet && headerRow == _draft.Layout.HeaderRow)
                {
                    if (_draft.RequiresLayoutConfirmation) { _draft.ConfirmLayout(); Render(); Verify(); }
                    return;
                }
                var session = await window._model.OpenChangeEditorAsync(sheet, headerRow);
                if (!CanReplace()) return;
                _session = session; _draft = new(session.Review, session.SchoolYear); _failure = null; _layoutOpen = true;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is ChangeParseException or InvalidDataException) {
                if (!CanReplace()) return;
                _failure = Tr(error.Message);
            }
            Render(); Verify();
        }

        private Button GroupLink(ChangeIssueGroup group, string prefix) => Row(prefix + group.Id, () => OpenGroup(group), _draft.GroupTitle(group),
            Trf($"{group.Rows.Count}行　{ChangeIssueGroup.DescribeRanges(group.Rows)}"));
        private Button RowLink(int row) => Row("change-editor-row-" + row, () => OpenRow(row), _draft.Edit(row).Excluded ? Trf($"{row}行目（除外）") : Trf($"{row}行目"),
            _draft.Summary(row), _draft.Issues(row) is { Count: > 0 } issues ? Trf($"要確認{issues.Count}項目") : null, _draft.Conflicts.Contains(row) ? Tr("以前の修正を選んでください。") : null);
        private StackPanel Rows(IReadOnlyList<int> rows, Func<int, UIElement> build) => Paged(rows, build);
        /// <summary>A workbook can have thousands of rows; only one part of them exists as controls.</summary>
        private StackPanel Paged<T>(IReadOnlyList<T> items, Func<T, UIElement> build)
        {
            var panel = Panel(); panel.Spacing = 8; Show(0); return panel;
            void Show(int start)
            {
                panel.Children.Clear();
                if (items.Count > RowsPerPage)
                {
                    var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    bar.Children.Add(Link(Tr("前へ"), () => Show(start - RowsPerPage), "change-rows-previous", start > 0));
                    bar.Children.Add(Link(Tr("次へ"), () => Show(start + RowsPerPage), "change-rows-next", start + RowsPerPage < items.Count));
                    var place = Text(Trf($"{start + 1}〜{Math.Min(start + RowsPerPage, items.Count)} / {items.Count}")); place.VerticalAlignment = VerticalAlignment.Center;
                    bar.Children.Add(place); panel.Children.Add(bar);
                }
                foreach (var item in items.Skip(start).Take(RowsPerPage)) panel.Children.Add(build(item));
            }
        }
        private StackPanel EditedPage()
        {
            var page = Panel(Heading(Tr("修正済み")));
            foreach (var group in _draft.Verification?.SavedGroups ?? []) page.Children.Add(GroupLink(group, "change-saved-"));
            return page;
        }
        private StackPanel AllRowsPage() => Panel(Heading(Tr("すべての行")), Rows(_draft.Table.RowIds(), RowLink));

        private void OpenGroup(ChangeIssueGroup group)
        {
            var selected = new HashSet<int>(); var replacement = ""; var title = _draft.GroupTitle(group);
            Open(Page);
            UIElement Page()
            {
                var verified = _draft.Verified; var active = _draft.ActiveRows(group);
                if (verified) selected.IntersectWith(active);
                var actions = new List<(Button Button, Func<bool> Enabled)>(); var checks = new Dictionary<int, CheckBox>();
                var section = Panel(Text(ChangeIssueGroup.DescribeRanges(group.Rows)));
                if (group.OffersPriorExclusion) section.Children.Add(Text(Tr("以前は除外されていました。")));
                var all = Check(Trf($"すべて選択（{active.Count}行）"), "change-select-all", active.Count > 0 && active.IsSubsetOf(selected), chosen =>
                {
                    if (chosen) selected.UnionWith(active); else selected.Clear();
                    foreach (var (row, check) in checks) Mark(check, selected.Contains(row));
                    Update();
                }, active.Count > 0);
                section.Children.Add(all);
                var column = group.Column >= 0 && group.Column < _draft.Table.Headers.Count ? _draft.Table.Headers[group.Column] : null;
                if (group.Saved is not null) Action(Tr("選んだ行のこの修正を解除"), ChangeGroupAction.Undo, "change-group-undo");
                if (group.Code == ChangeErrorCode.WeekdayMismatch) Action(Tr("選んだ行の曜日を補完"), ChangeGroupAction.DeriveWeekday, "change-group-weekday", () => _draft.CanDeriveWeekday(selected));
                if (group.Code != ChangeErrorCode.WeekdayOnly && column is not null)
                {
                    section.Children.Add(Input(Trf($"{column}の修正値"), replacement, "change-group-value", value => { replacement = value; Update(); }));
                    Action(Tr("選んだ行に入力"), ChangeGroupAction.Value, "change-group-apply-value", () => !string.IsNullOrWhiteSpace(replacement));
                }
                if (group.Carryover is not null)
                    Action(group.OffersPriorExclusion ? Tr("選んだ行に以前の除外を適用") : Tr("選んだ行を今回除外"), ChangeGroupAction.Exclude, "change-confirm-carryover-exclusion");
                else if (group.Saved != SavedCorrection.Excluded) Action(Tr("選んだ行を除外"), ChangeGroupAction.Exclude, "change-group-exclude");
                var rows = Panel(SettingsSectionTitle(Tr("対象の行")), Rows(group.Rows, row =>
                {
                    var check = Check(Trf($"{row}行目を選択"), "change-select-row-" + row, selected.Contains(row), chosen =>
                    {
                        if (chosen) selected.Add(row); else selected.Remove(row);
                        Mark(all, active.IsSubsetOf(selected)); Update();
                    }, active.Contains(row));
                    checks[row] = check;
                    return Panel(check, Row("change-editor-row-" + row, () => OpenRow(row), Trf($"{row}行目を編集"),
                        _draft.Issues(row) is { Count: > 0 } issues ? Trf($"要確認{issues.Count}項目") : null,
                        group.Code == ChangeErrorCode.WeekdayMismatch ? _draft.WeekdayComparison(row) : null, _draft.Summary(row)));
                }));
                Update();
                // The rows are listed again only when their state really changed, so that a finished check does not move what is being read.
                _verified = () => { if (!verified || !_draft.ActiveRows(group).SetEquals(active)) Render(); };
                return Panel(Heading(title), Card(section), Card(rows));

                void Action(string label, ChangeGroupAction action, string id, Func<bool>? enabled = null)
                {
                    var button = Link(label, () => { _draft.Apply(group, action, selected, replacement); Back(); Verify(); }, id);
                    actions.Add((button, enabled ?? (() => true))); section.Children.Add(button);
                }
                void Update() { foreach (var (button, enabled) in actions) button.IsEnabled = _draft.Verified && selected.Count > 0 && enabled(); }
            }
        }
        /// <summary>Listens to the state and not to clicks, so that a screen reader's own toggling counts too.</summary>
        private CheckBox Check(string label, string id, bool value, Action<bool> changed, bool enabled = true)
        {
            var check = new CheckBox { Content = label, IsChecked = value, IsEnabled = enabled }; AutomationProperties.SetAutomationId(check, id);
            void Report(object sender, RoutedEventArgs args) { if (!_marking) changed(check.IsChecked == true); }
            check.Checked += Report; check.Unchecked += Report;
            return check;
        }
        /// <summary>Shows a state that follows from something else and is no decision of its own.</summary>
        private void Mark(CheckBox check, bool value) { _marking = true; try { check.IsChecked = value; } finally { _marking = false; } }

        private void OpenRow(int row)
        {
            Open(Page);
            UIElement Page()
            {
                var page = Panel(Heading(Trf($"{row}行目"))); AutomationProperties.SetAutomationId(page, "change-editor-form-" + row);
                if (_draft.Conflicts.Contains(row))
                {
                    var section = Panel(SettingsSectionTitle(Tr("同じ内容の行の確認")));
                    section.Children.Add(Paged(_draft.PriorEntries(row), entry =>
                    {
                        var details = PriorEdit(entry); var usable = _draft.PriorEdit(entry, row) is not null;
                        details.Children.Add(Link(Trf($"以前の{entry.Row}行目の修正を使う"), () => { _draft.UsePrior(entry, row); Changed(render: true); }, "change-use-prior-" + entry.Row, usable));
                        if (!usable) details.Children.Add(Warning(Tr("以前の修正を適用する列を確認できません。現在の項目に修正値を入力してください。")));
                        return details;
                    }));
                    section.Children.Add(Link(Tr("この行の入力を使う"), () => { _draft.KeepRow(row); Changed(render: true); }, "change-keep-row"));
                    page.Children.Add(Card(section));
                }
                var problems = Panel(); page.Children.Add(problems); ShowProblems();
                var fields = Panel(SettingsSectionTitle(Tr("元の記載と訂正")));
                CheckBox? weekday = null;
                for (var index = 0; index < _draft.Table.Headers.Count; index++)
                {
                    var column = index; var header = _draft.Table.Headers[column];
                    fields.Children.Add(SettingsSectionTitle(header));
                    fields.Children.Add(SettingsDescription(_draft.WrittenText(row, column)));
                    var input = Input(header, _draft.FieldText(row, column), "change-editor-field-" + column, value =>
                    {
                        _draft.SetValue(row, column, value);
                        if (weekday is not null) Mark(weekday, _draft.Edit(row).DeriveWeekday);
                        Changed();
                    });
                    input.Header = null; AutomationProperties.SetName(input, header);
                    fields.Children.Add(input);
                    if (_draft.Table.Issues(row).ContainsKey(column) && !_draft.Edit(row).Values.ContainsKey(column))
                        fields.Children.Add(Link(Tr("この値で確定"), () => { _draft.KeepWritten(row, column); Changed(render: true); }, "change-keep-value-" + column));
                }
                page.Children.Add(Card(fields));
                var options = Panel();
                if (_draft.Table.WeekdayColumn is not null)
                {
                    weekday = Check(Tr("曜日を日付から補完"), "change-derive-weekday", _draft.Edit(row).DeriveWeekday, chosen => { _draft.SetWeekday(row, chosen); Changed(render: true); });
                    options.Children.Add(weekday);
                }
                var excluded = Check(Tr("この行を除外"), "change-exclude-row", _draft.Edit(row).Excluded, chosen => { _draft.SetExcluded(row, chosen); Changed(); });
                options.Children.Add(excluded);
                options.Children.Add(Link(Tr("この行を元のファイルの値に戻す"), () => { _draft.Reset(row); Changed(render: true); }, "change-reset-row"));
                page.Children.Add(Card(options));
                _verified = ShowProblems;
                return page;

                void ShowProblems()
                {
                    problems.Children.Clear();
                    if (_draft.Issues(row) is not { Count: > 0 } issues) return;
                    var section = Panel(SettingsSectionTitle(Tr("確認する項目")));
                    foreach (var issue in issues) section.Children.Add(Warning(_draft.ProblemLabel(issue)));
                    problems.Children.Add(Card(section));
                }
            }
            void Changed(bool render = false) { if (render) Render(); Verify(render ? 0 : 300); }
        }

        private void OpenPreview()
        {
            ChangeResolution resolution; int omitted;
            try { (resolution, omitted) = _draft.Preview(_closed.Token); _failure = null; }
            catch (ChangeParseException error) { _failure = Tr(error.Message); Render(top: true); return; }
            var selected = "";
            Open(Page);
            UIElement Page()
            {
                var page = Panel(Heading(Tr("時間割のプレビュー")));
                if (omitted > 0) page.Children.Add(SettingsDescription(Trf($"確認中の{omitted}行を省いたプレビューです。")));
                var classes = resolution.Records.Select(change => change.DisplayClassName)
                    .Concat(ClassSelection.Candidates.Where(cls => resolution.Unresolved.Any(target => target.Scope.Includes(cls)))).Distinct().Order(StringComparer.Ordinal).ToArray();
                var picker = new ComboBox { Header = Tr("クラス"), ItemsSource = classes.Select(ClassSelection.Display).Prepend(Tr("すべて")).ToArray(),
                    SelectedIndex = Array.IndexOf(classes, selected) + 1, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetAutomationId(picker, "change-preview-class");
                var warnings = Panel(); page.Children.Add(warnings);
                var results = Panel(); page.Children.Add(picker); page.Children.Add(results); Fill();
                picker.SelectionChanged += (_, _) => { selected = picker.SelectedIndex > 0 ? classes[picker.SelectedIndex - 1] : ""; Fill(); };
                _verified = () => { };
                return page;
                void Fill()
                {
                    results.Children.Clear();
                    var pending = resolution.Unresolved.Where(target => selected.Length == 0 || target.Scope.Includes(selected)).ToArray();
                    warnings.Children.Clear();
                    if (pending.Length > 0) warnings.Children.Add(window.PendingWarning(pending, "change-preview-pending-targets"));
                    results.Children.Add(Paged(ScheduleChange.SourceRowGroups(resolution.Records.Where(change => selected.Length == 0 || change.DisplayClassName == selected)).ToArray(), group =>
                    {
                        var change = group[0];
                        var names = window._model.Presentation.ChangeNames(change);
                        var fields = Panel(DataField(Tr("日付"), FullDate(change.ChangeDate)),
                            DataField(Tr("クラス"), ClassNames(group.Select(item => item.DisplayClassName))));
                        AddTargetFields(fields, change);
                        void Field(string label, string value)
                        {
                            if (!string.IsNullOrWhiteSpace(value)) fields.Children.Add(DataField(label, DisplayText.FullWidthKana(value)));
                        }
                        if (change.Period.Length > 0) Field(Tr("時限"), change.DisplayPeriod);
                        Field(Tr("変更前"), names.Before.DetailSubject);
                        Field(Tr("変更前の教員"), names.Before.DetailTeacher);
                        Field(Tr("変更前の教室"), names.Before.DetailRoom);
                        Field(Tr("変更後"), names.After.DetailSubject);
                        Field(Tr("変更後の教員"), names.After.DetailTeacher);
                        Field(Tr("変更後の教室"), names.After.DetailRoom);
                        Field(Tr("備考"), change.Note);
                        var original = Panel();
                        if (change.BeforeSubject.Length > 0) original.Children.Add(DataField(Tr("変更前"), change.BeforeSubject));
                        if (change.AfterSubject.Length > 0) original.Children.Add(DataField(Tr("変更後"), change.AfterSubject));
                        if (change.RawText.Length > 0) original.Children.Add(Text(change.OriginalForDisplay));
                        fields.Children.Add(Fold(Tr("元の記載"), original));
                        return Card(fields);
                    }));
                }
            }
        }

        private StackPanel ConfirmPage() => Panel(Heading(Tr("個人修正を反映しますか？")), Text(_draft.ConfirmationText()));
        private StackPanel LeavePage() => Panel(Heading(Tr("入力した修正を破棄しますか？")), Text(Tr("反映していない修正は残りません。")),
            Link(Tr("破棄して閉じる"), () => { _leaving = true; _dialog?.Hide(); }, "change-discard"));
        private async Task PrimaryAsync()
        {
            if (!Available || _saving || !_draft.CanApply) return;
            if (!_confirming) { _failure = null; Open(ConfirmPage); return; }
            _saving = true; UpdatePrimary();
            _host.Child = Heading(Tr("修正を保存しています。"));
            try { _failure = await window._model.SaveChangeEditsAsync(_session, _draft.Reviewed, _draft.Edits.ToDictionary()); }
            finally { _saving = false; }
            if (_failure is null) { _leaving = true; _dialog?.Hide(); }
            else { Back(); }
        }
    }
}
