using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

/// <summary>Editors keep their controls while the app updates in the background, so typing is not interrupted.</summary>
public sealed partial class MainWindow
{
    private string? _formPage;
    private Action? _formRefresh;
    private CountdownDraft? _countdownDraft;
    private CountdownLibrary? _countdownOpened;
    private CountdownLibrary? _pickerOpened;
    private CountdownOriginEdit? _countdownOrigin;
    private bool _countdownTargetChanged;
    private string _countdownReturn = "countdown";
    private CountdownRegistration? _countdownReplacing;
    private int _countdownYear;
    private string _countdownYearText = "", _countdownQuery = "";

    /// <summary>Updates an open editor in place. False when the page has to be built.</summary>
    private bool RefreshForm()
    {
        if (_formPage != _page || _renderedPage != _page || _formRefresh is null || PageContent.Children.Count == 0) { _formPage = null; _formRefresh = null; return false; }
        _formRefresh(); UpdateStatus(); return true;
    }
    private void RebuildForm() { _formPage = null; Render(); }
    private void Refill(Panel host, IEnumerable<UIElement> elements)
    {
        host.Children.Clear();
        foreach (var element in elements) { RegisterPopupTree(element); host.Children.Add(element); }
        host.Visibility = host.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Task PickCountdownEvent(CountdownRegistration? replacing)
    {
        _pickerOpened = _model.Countdown;
        _countdownReplacing = replacing; _countdownYear = replacing?.Reference?.Year ?? _model.Today.SchoolYear();
        _countdownYearText = _countdownQuery = ""; return OpenPage("countdown.pick");
    }
    private void BuildCountdownPicker()
    {
        TitleText(Tr("学校行事を選ぶ"), "page-countdown-pick");
        Add(WrappingIconButton(Tr("戻る"), "back", () => OpenPage(_countdownReplacing is null ? "countdown" : "countdown.item"), "back-countdown"));
        var today = _model.Today.SchoolYear();
        var years = new[] { today - 1, today, today + 1, _countdownYear }.Concat(_model.SavedEventYears).Where(y => y is >= 1900 and <= 9998).Distinct().Order().ToArray();
        var year = Identified(new ComboBox { ItemsSource = years.Select(y => Trf($"{y}年度")).ToArray(), SelectedIndex = Array.IndexOf(years, _countdownYear) }, "countdown-year");
        year.SelectionChanged += (_, _) => { if (year.IsLoaded && year.SelectedIndex >= 0 && years[year.SelectedIndex] != _countdownYear) { _countdownYear = years[year.SelectedIndex]; _formRefresh?.Invoke(); } };
        var other = Identified(new TextBox { Text = _countdownYearText }, "countdown-year-text");
        other.TextChanged += (_, _) =>
        {
            _countdownYearText = other.Text;
            if (other.Text.Length != 4 || !int.TryParse(other.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var typed) || typed is < 1900 or > 9998 || typed == _countdownYear) return;
            _countdownYear = typed; year.SelectedIndex = Array.IndexOf(years, typed); _formRefresh?.Invoke();
        };
        var missing = Panel(SettingsDescription(Tr("行事ID付きの学校行事は未取得です。")), OperationButton(Tr("この年度の学校行事を取得"), () => _model.FetchEventsAsync(_countdownYear), "countdown-fetch"));
        var failure = Panel(); missing.Children.Add(failure);
        Add(Card(Panel(SettingField(Tr("学校年度"), year), SettingField(Tr("別の学校年度を入力"), other), missing)));
        var query = Identified(new TextBox { Text = _countdownQuery, PlaceholderText = Tr("行事名を検索"), HorizontalAlignment = HorizontalAlignment.Stretch }, "countdown-search");
        AutomationProperties.SetName(query, Tr("行事名を検索"));
        query.TextChanged += (_, _) => { _countdownQuery = query.Text; _formRefresh?.Invoke(); };
        Add(query);
        var list = Panel(); Add(list); object? shown = null;
        _formPage = _page;
        _formRefresh = () =>
        {
            var complete = _model.HasIdentifiedEvents(_countdownYear);
            missing.Visibility = complete ? Visibility.Collapsed : Visibility.Visible;
            Refill(failure, _model.EventsUpdateFor(_countdownYear) is { } message ? [CountdownWarning(message)] : []);
            var state = (_countdownYear, _countdownQuery, _model.CountdownEvents, _model.Countdown, complete);
            if (state.Equals(shown)) return;
            shown = state;
            var search = CultureInfo.GetCultureInfo("ja-JP").CompareInfo;
            var events = _model.CountdownEvents.Where(e => e.Reference.Year == _countdownYear && search.IndexOf(e.Dates.Title, _countdownQuery.Trim(),
                CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreNonSpace) >= 0).ToArray();
            if (events.Length == 0) { Refill(list, complete ? [SettingsDescription(_countdownQuery.Trim().Length == 0 ? Tr("この年度の学校行事はありません。") : Tr("検索に一致する行事はありません。"))] : []); return; }
            Refill(list, [SettingsGroup(events.Select((e, index) =>
            {
                var existing = _model.Countdown.Registrations.FirstOrDefault(r => r.Reference == e.Reference && r.Id != _countdownReplacing?.Id);
                return (UIElement)SettingsRow(e.Dates.Title, () => existing is not null ? OpenCountdownItem(existing.Id)
                    : EditCountdown(new(e, _countdownReplacing), "countdown.pick"), "countdown-event-" + index, existing is null ? null : Tr("登録済み"), CountdownSpans(e.Dates), "calendar");
            }).ToArray())]);
        };
        _formRefresh();
    }

    private Task EditCountdown(CountdownDraft draft, string returnPage)
    {
        _countdownOpened = returnPage == "countdown.pick" && _countdownReplacing is not null ? _pickerOpened : _model.Countdown;
        _countdownDraft = draft; _countdownReturn = returnPage; _countdownOrigin = null; _countdownTargetChanged = false; _formPage = null;
        return OpenPage("countdown.edit");
    }
    private ToggleSwitch CountdownToggle(string header, bool value, string id, Action<bool> set)
    {
        var toggle = Identified(Switch(header, value), id);
        toggle.Toggled += (_, _) => { if (!toggle.IsLoaded) return; set(toggle.IsOn); RebuildForm(); };
        return toggle;
    }
    /// <summary>Written out, because the picker otherwise follows the region of Windows rather than the language of the app.</summary>
    private static string PickerDateFormat => Localization.IsEnglish ? "{month.abbreviated} {day.integer}, {year.full}" : "{year.full}/{month.integer}/{day.integer}";
    private static StackPanel CountdownDate(string label, DateOnly value, string id, Action<DateOnly> set)
    {
        // Noon keeps the same calendar day in every time zone the PC may use.
        static DateTimeOffset Noon(DateOnly day) => new(day.ToDateTime(new TimeOnly(12, 0)));
        var picker = Identified(new CalendarDatePicker { Language = Platform.DisplayLanguage.Tag, DateFormat = PickerDateFormat, MinDate = Noon(new(1900, 1, 1)), MaxDate = Noon(new(9998, 12, 31)), Date = Noon(value), FirstDayOfWeek = Windows.Globalization.DayOfWeek.Sunday }, id);
        var current = value;
        picker.DateChanged += (_, args) =>
        {
            if (args.NewDate is not { } date) { picker.Date = Noon(current); return; }
            var day = DateOnly.FromDateTime(date.LocalDateTime);
            if (day == current) return;
            current = day; set(day);
        };
        return SettingField(label, picker);
    }

    private void BuildCountdownEditor()
    {
        if (_countdownDraft is not { } draft) { _page = _renderedPage = "countdown"; BuildCountdownList(); return; }
        TitleText(draft.IsAutomatic ? Tr("試験の自動表示") : Tr("カウントダウンを設定"), "page-countdown-edit");
        Task Close() { _countdownDraft = null; _countdownOrigin = null; return OpenPage(_countdownReturn); }
        var refreshes = new List<Action>();
        void Changed() { foreach (var refresh in refreshes) refresh(); }
        StackPanel Live(Func<IEnumerable<UIElement>> content) { var host = Panel(); refreshes.Add(() => Refill(host, content())); return host; }
        TextBox Input(string value, string id, Action<string> set)
        {
            var box = Identified(new TextBox { Text = value }, id);
            box.TextChanged += (_, _) => { set(box.Text); Changed(); };
            return box;
        }

        var plan = Panel();
        if (draft.IsAutomatic)
        {
            plan.Children.Add(CountdownToggle(Tr("自動表示を有効にする"), draft.Enabled, "countdown-enabled", value => draft.Enabled = value));
            if (draft.Enabled)
            {
                var modes = Enum.GetValues<CountdownExamMode>();
                var mode = Identified(new ComboBox { ItemsSource = modes.Select(CountdownAutomatic.ModeLabel).ToArray(), SelectedIndex = Array.IndexOf(modes, draft.Mode) }, "countdown-mode");
                mode.SelectionChanged += (_, _) => { if (mode.IsLoaded && mode.SelectedIndex >= 0) { draft.Mode = modes[mode.SelectedIndex]; Changed(); } };
                plan.Children.Add(SettingField(Tr("試験を選ぶ方法"), mode));
            }
        }
        else if (draft.Published is { } published)
        {
            plan.Children.Add(DataField(Tr("学校公表の名称"), published.Title)); plan.Children.Add(Text(CountdownSpans(published)));
            plan.Children.Add(SettingField(Tr("自分用の名称（任意）"), Input(draft.Title, "countdown-name", value => draft.Title = value)));
        }
        else
        {
            plan.Children.Add(SettingField(Tr("予定の名前"), Input(draft.Title, "countdown-name", value => draft.Title = value)));
            plan.Children.Add(CountdownDate(Tr("開始日"), draft.Start, "countdown-start-date", day => { draft.Start = day; Changed(); }));
            plan.Children.Add(CountdownToggle(Tr("終了日を設定"), draft.HasEnd, "countdown-has-end", value => { draft.HasEnd = value; if (value && draft.End < draft.Start) draft.End = draft.Start; }));
            if (draft.HasEnd) plan.Children.Add(CountdownDate(Tr("終了日"), draft.End, "countdown-end-date", day => { draft.End = day; Changed(); }));
            plan.Children.Add(Live(() => draft.EndsBeforeStart ? [CountdownWarning(Tr("終了日は開始日以降にしてください。"))] : []));
        }
        Add(SettingsSectionTitle(draft.IsAutomatic ? Tr("対象") : Tr("予定"))); Add(Card(plan));

        if (!draft.IsAutomatic || draft.Enabled)
        {
            var display = Panel(CountdownToggle(Tr("ホームに表示"), draft.Preferences.ShowsOnHome, "countdown-shows-home", value => draft.Preferences = draft.Preferences with { ShowsOnHome = value }));
            var starts = CountdownLookaheads.All;
            var start = Identified(new ComboBox { ItemsSource = starts.Select(value => value.Label()).ToArray(), SelectedIndex = starts.ToList().IndexOf(draft.Preferences.Lookahead) }, "countdown-lookahead");
            start.SelectionChanged += (_, _) => { if (start.IsLoaded && start.SelectedIndex >= 0) draft.Preferences = draft.Preferences with { Lookahead = starts[start.SelectedIndex] }; };
            display.Children.Add(SettingField(Tr("表示開始"), start));
            display.Children.Add(CountdownToggle(Tr("進捗を表示"), draft.Preferences.ShowsProgress, "countdown-shows-progress", value => draft.ShowProgress(value, _model.Today)));
            if (draft.Preferences.ShowsProgress)
            {
                if (draft.IsAutomatic) display.Children.Add(CountdownOriginFields(draft, refreshes, Changed));
                else
                {
                    display.Children.Add(CountdownDate(Tr("進捗の起点日"), draft.Preferences.ProgressStart ?? _model.Today, "countdown-origin", day => { draft.Preferences = draft.Preferences with { ProgressStart = day }; Changed(); }));
                    display.Children.Add(Live(() => draft.OriginNotBeforeGoal ? [CountdownWarning(Tr("進捗の起点日は、開始日より前に設定してください。"))] : []));
                }
                display.Children.Add(SettingField(Tr("進捗の表示名"), Input(draft.Preferences.ProgressLabel ?? CountdownPreferences.DefaultProgressLabel, "countdown-progress-label",
                    value => draft.Preferences = draft.Preferences with { ProgressLabel = value })));
                display.Children.Add(SettingsDescription(Tr("空欄にすると表示名を表示しません")));
            }
            Add(SettingsSectionTitle(Tr("ホーム・進捗"))); Add(Card(display));

            var notices = Panel(CountdownToggle(Tr("通知を予約"), draft.Preferences.Notifications, "countdown-notifications", value => draft.Preferences = draft.Preferences with { Notifications = value }));
            if (draft.Preferences.Notifications)
            {
                for (var index = 0; index < draft.Reminders.Count; index++)
                {
                    var reminder = draft.Reminders[index];
                    var days = Input(reminder.Text, "countdown-reminder-days-" + index, reminder.Enter);
                    days.InputScope = new() { Names = { new(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) } };
                    var time = Identified(new TimePicker { ClockIdentifier = "24HourClock", Time = new(reminder.Value.Hour, reminder.Value.Minute, 0) }, "countdown-reminder-time-" + index);
                    time.TimeChanged += (_, args) => { reminder.SetTime(args.NewTime.Hours, args.NewTime.Minutes); Changed(); };
                    AutomationProperties.SetName(days, Tr("予定の何日前"));
                    var timing = Identified(Text(Tr("通知する日"), 15), "countdown-reminder-label-" + index);
                    var unit = SettingsDescription(""); unit.VerticalAlignment = VerticalAlignment.Center;
                    void ShowUnit() => unit.Text = Localization.IsEnglish && days.Text.Trim() == "1" ? Tr("日前（単数）") : Tr("日前");
                    days.TextChanged += (_, _) => ShowUnit();
                    ShowUnit();
                    var input = new Grid { ColumnSpacing = 6 };
                    input.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    input.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    input.Children.Add(SettingInput(days)); Grid.SetColumn(unit, 1); input.Children.Add(unit);
                    notices.Children.Add(Panel(timing, input));
                    notices.Children.Add(SettingField(Tr("日本時間の通知時刻"), time));
                    if (draft.Reminders.Count > 1) notices.Children.Add(Button(Tr("この通知条件を削除"), () => { draft.Reminders.Remove(reminder); RebuildForm(); return Task.CompletedTask; }, "countdown-delete-reminder-" + index));
                }
                notices.Children.Add(Button(Tr("通知条件を追加"), () => { draft.AddReminder(); RebuildForm(); return Task.CompletedTask; }, "countdown-add-reminder"));
                notices.Children.Add(Live(() => draft.RemindersInvalid ? [CountdownWarning(Tr("通知の日数・時刻を確認し、同じ条件は一つにしてください。"))] : []));
                notices.Children.Add(SettingsDescription(CountdownPowerNote));
            }
            Add(SettingsSectionTitle(Tr("通知（日本時間）"))); Add(Card(notices));
        }
        if (draft.IsAutomatic && !(draft.Enabled && draft.Preferences.ShowsProgress) && _countdownOrigin is not null)
            Add(Card(Button(Tr("起点日の変更を取り消す"), () => { _countdownOrigin = null; RebuildForm(); return Task.CompletedTask; }, "countdown-origin-undo")));

        Add(Live(() => _model.CountdownMessage is { } message ? [CountdownWarning(message)] : []));
        var saving = false;
        var save = AccentButton(Tr("保存"), async () =>
        {
            if (saving || !CanSaveCountdown(draft)) return;
            saving = true;
            try
            {
                var visit = _pageVersion;
                var origin = _countdownOrigin;
                var automatic = draft.IsAutomatic ? draft.Automatic() : null;
                var registration = draft.IsAutomatic ? null : draft.Registration();
                var saved = automatic is null ? await _model.SaveCountdownAsync(registration!, _countdownOpened)
                    : await _model.SaveCountdownAutomaticAsync(automatic, origin, _countdownOpened);
                if (!saved)
                {
                    _model.ReportWriteFailure(_model.CountdownMessage ?? Tr("カウントダウンを保存できません。前の設定を保持しています。"));
                    if (visit == _pageVersion && _countdownDraft == draft) _formRefresh?.Invoke();
                    return;
                }
                if (_countdownDraft == draft) _countdownOpened = _model.Countdown;
                if (visit != _pageVersion || _page != "countdown.edit" || draft != _countdownDraft || !CanSaveCountdown(draft)
                    || (automatic is null ? registration != draft.Registration() : automatic != draft.Automatic() || origin != _countdownOrigin)) return;
                if (_countdownReturn == "countdown.pick") { _countdownDraft = null; await OpenCountdownItem(draft.Id); }
                else await Close();
            }
            finally { saving = false; }
        }, "countdown-save");
        refreshes.Add(() => save.IsEnabled = CanSaveCountdown(draft));
        Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { save, Button(Tr("キャンセル"), Close, "countdown-cancel") } });
        _formPage = _page; _formRefresh = Changed;
        Changed();
    }
    private bool CanSaveCountdown(CountdownDraft draft)
    {
        if (!draft.CanSave) return false;
        if (_countdownOrigin is not { } edit) return true;
        return _model.PreviewCountdownAutomatic(draft.Automatic())?.ExamProgress is { } exam && exam.Key == edit.Key
            && !(exam.Key.IsPrivate && !_model.CountdownClassOriginsReadable && !_model.CountdownClassOriginsDamaged) && !(edit.Date >= exam.Goal);
    }
    private StackPanel CountdownOriginFields(CountdownDraft draft, List<Action> refreshes, Action changed)
    {
        var host = Panel(); object? shown = null;
        Button Act(string label, string id, CountdownOriginEdit? edit) => Button(label, () => { _countdownOrigin = edit; _countdownTargetChanged = false; changed(); return Task.CompletedTask; }, id);
        // Added before the save button's refresh, so a dropped edit is seen by it.
        refreshes.Add(() =>
        {
            var exam = _model.PreviewCountdownAutomatic(draft.Automatic())?.ExamProgress;
            if (_countdownOrigin is { } stale && stale.Key != exam?.Key) { _countdownOrigin = null; _countdownTargetChanged = true; }
            var unreadable = exam?.Key.IsPrivate == true && !_model.CountdownClassOriginsReadable;
            var state = (exam, unreadable, _countdownOrigin, _countdownTargetChanged);
            if (state.Equals(shown)) return;
            shown = state;
            var parts = new List<UIElement>();
            if (_countdownTargetChanged) parts.Add(CountdownWarning(Tr("対象の試験が変わりました。起点日を選び直してください。他の編集中の設定は保持しています。")));
            if (exam is null) parts.Add(SettingsDescription(Tr("対象の試験を確認できると、この試験だけの起点日を設定できます。")));
            else if (_countdownOrigin is { } edit)
            {
                if (edit.Date is { } date)
                {
                    parts.Add(DataField(Tr("進捗の起点日"), Tr("カスタム")));
                    parts.Add(CountdownDate(Tr("この試験に適用する日"), date, "countdown-origin", day => { _countdownOrigin = edit with { Date = day }; changed(); }));
                    if (date >= exam.Goal) parts.Add(CountdownWarning(Tr("進捗の起点日は、目標日より前に設定してください。")));
                }
                else parts.Add(DataField(Tr("進捗の起点日"), Tr("自動に戻す")));
                parts.Add(Act(Tr("起点日の変更を取り消す"), "countdown-origin-undo", null));
            }
            else
            {
                parts.AddRange(CountdownOriginSummary(exam.Origin));
                if (exam.Origin.Date >= exam.Goal) parts.Add(CountdownWarning(Tr("進捗の起点日は、目標日より前に設定してください。")));
                if (unreadable) parts.Add(CountdownWarning(Tr("保存した起点日を読み込めないため、確認できる試験情報から自動で計算しています。")));
                if (_model.CountdownClassOriginsDamaged && unreadable) parts.Add(SettingsDescription(Tr("起点日を設定し直して保存すると、読み込めないデータを別に残して置き換えます。")));
                if (!unreadable || _model.CountdownClassOriginsDamaged)
                {
                    var before = exam.Goal.AddDays(-1);
                    parts.Add(Act(exam.Origin.Date is null ? Tr("起点日を設定") : Tr("この試験だけ起点日を変更"), "countdown-origin-change", new(exam.Key, exam.Origin.Date ?? (_model.Today < before ? _model.Today : before))));
                    if (exam.Origin.State == CountdownOriginState.Custom) parts.Add(Act(Tr("試験発表から自動に戻す"), "countdown-origin-automatic", new(exam.Key, null)));
                }
            }
            Refill(host, parts);
        });
        return host;
    }
}
