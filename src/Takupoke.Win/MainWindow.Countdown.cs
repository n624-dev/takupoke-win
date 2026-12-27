using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private Guid _countdownItem;
    private Guid? _failedCountdownDeletion;
    private string? _countdownNoticeTarget;
    private bool _countdownNoticeMissing;
    private static string CountdownDay(DateOnly day) => DateText.Full(day);
    private static string CountdownSpan(CountdownRange range) => DateText.Period(range.Start, range.End);
    private static string CountdownSpans(CountdownDates dates) => string.Join(Tr("、"), dates.Ranges.Select(CountdownSpan));
    private static T Identified<T>(T element, string id) where T : FrameworkElement { AutomationProperties.SetAutomationId(element, id); return element; }
    private TextBlock CountdownWarning(string text) { var block = Text(text); block.Foreground = WarningBrush; return block; }

    private Task OpenCountdownItem(Guid id)
    { _countdownItem = id; _countdownNoticeTarget = null; _countdownNoticeMissing = false; return OpenPage("countdown.item"); }
    private void OpenCountdownNotice(Guid id, string target)
    {
        _countdownItem = id; _countdownNoticeTarget = target; _countdownNoticeMissing = false;
        ShowWindow(); _ = OpenPage("countdown.item");
    }
    private Task OpenCountdownList() { _countdownNoticeMissing = false; return OpenPage("countdown"); }

    /// <summary>One item as a row that opens its details.</summary>
    private Button CountdownRow(CountdownCard card, string id, bool list)
    {
        var button = SettingsRow(card.Title, () => OpenCountdownItem(card.Id), id, icon: "clock");
        var content = CountdownContent(card, list);
        foreach (var text in content.Children.OfType<TextBlock>()) text.IsTextSelectionEnabled = false;
        Grid.SetColumn(content, 1);
        var row = (Grid)button.Content; row.Children.RemoveAt(1); row.Children.Insert(1, content);
        AutomationProperties.SetName(button, string.Join(Tr("、"), content.Children.Select(child => child switch
        { TextBlock text => text.Text, ProgressBar bar => AutomationProperties.GetName(bar) + " " + (int)bar.Value + "%", _ => "" }).Where(text => text.Length > 0)));
        return button;
    }
    private StackPanel CountdownContent(CountdownCard card, bool list)
    {
        var heading = Text(card.Title, 16); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var content = Panel(heading); content.Spacing = 4;
        if (card.Dates is { } dates)
        {
            var phase = Text(dates.Phase(_model.Today).Label, 15); phase.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            content.Children.Add(phase); content.Children.Add(SettingsDescription(CountdownSpans(dates)));
            var progress = card.Progress(_model.Today);
            if (progress.State == CountdownProgressState.Value)
            {
                var label = card.Preferences.DisplayedProgressLabel;
                if (label.Length > 0)
                {
                    var progressName = SettingsDescription(label);
                    progressName.MaxLines = 3;
                    progressName.TextTrimming = TextTrimming.CharacterEllipsis;
                    content.Children.Add(progressName);
                }
                var bar = Identified(new ProgressBar { Minimum = 0, Maximum = 100, Value = progress.Fraction * 100, HorizontalAlignment = HorizontalAlignment.Stretch }, "countdown-progress");
                AutomationProperties.SetName(bar, label.Length > 0 ? label : CountdownPreferences.DefaultProgressLabel);
                content.Children.Add(bar);
            }
        }
        if (card.Availability.Label() is { } status) content.Children.Add(SettingsDescription(status));
        if (list && _model.CountdownNoticeStatuses.GetValueOrDefault((card.Id, card.TargetKey)) is { } notice) content.Children.Add(SettingsDescription(notice));
        if (!card.Preferences.ShowsOnHome) content.Children.Add(SettingsDescription(Tr("ホームに表示しない")));
        return content;
    }

    private void AddCountdownHome()
    {
        if (_model.CountdownStorage is CountdownStorageState.Unavailable or CountdownStorageState.Corrupt)
        { Add(ScheduleNotice(Tr("カウントダウンを読み込めません"), "", Tr("カウントダウンを開く"), "clock", OpenCountdownList)); return; }
        if (!_model.Countdown.IsConfigured) return;
        var cards = CountdownCard.Home(_model.CountdownResult.Cards, _model.Today);
        Add(ScheduleHeading(Tr("カウントダウン"), "clock"));
        var rows = cards.Select((card, index) => (UIElement)CountdownRow(card, "countdown-home-card-" + index, list: false)).ToList();
        if (cards.Count == 0 && _model.CountdownResult.Cards.FirstOrDefault(c => c.Availability != CountdownAvailability.Available)?.Availability.Label() is { } status)
            rows.Add(SettingsDescription(status));
        rows.Add(SettingsRow(Tr("すべて見る"), OpenCountdownList, "countdown-all", icon: "list"));
        Add(SettingsGroup([.. rows]));
    }

    private void BuildCountdownList()
    {
        TitleText(Tr("カウントダウン"), "page-countdown"); BackToSettings();
        if (_countdownNoticeMissing) Add(Card(Text(Tr("通知の対象は変更または削除されています。現在の予定を表示しています。"))));
        if (_model.CountdownMessage is { } message) Add(Card(Text(message)));
        if (_model.CountdownStorage is CountdownStorageState.Unavailable or CountdownStorageState.Corrupt)
        {
            var actions = Panel(WrappingIconButton(Tr("読み込みを再試行"), "refresh", _model.RetryCountdownAsync, "countdown-retry"),
                WrappingIconButton(Tr("予約済み通知を取り消す"), "bell-off", async () =>
                {
                    if (await Dialog(Tr("予約済み通知を取り消しますか？"), Text(Tr("カウントダウンの予約済み通知を取り消します。元のファイルは保持します。")), Tr("通知を取り消す"), Tr("キャンセル")) == ContentDialogResult.Primary)
                        await _model.StopCountdownNoticesAsync();
                }, "countdown-stop-notices"));
            if (_model.CountdownStorage == CountdownStorageState.Corrupt)
            {
                var reset = Button(Tr("元のファイルを保全して初期化"), async () =>
                {
                    if (await Dialog(Tr("カウントダウンを初期化しますか？"), Text(Tr("元のファイルをこのPC内に保全し、空の一覧から再開します。予約済みのカウントダウン通知を確認し、確認できた予約を取り消します。")), Tr("初期化"), Tr("キャンセル")) == ContentDialogResult.Primary)
                        await _model.ResetCorruptCountdownAsync();
                }, "countdown-reset");
                if (!_accessibility.HighContrast)
                    reset.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(ReadableTextColor(LinkColor("red"), RootGrid.ActualTheme == ElementTheme.Dark));
                actions.Children.Add(reset);
            }
            Add(Card(actions)); return;
        }
        if (_model.CountdownLoading) { Add(Card(Text(Tr("カウントダウンを読み込み中⋯")))); return; }
        var automatic = _model.Countdown.Automatic; var cards = _model.CountdownResult.Cards;
        Add(SettingsGroup(SettingsRow(Tr("試験の自動表示"), () => EditCountdown(new(automatic), "countdown"), "countdown-automatic", automatic.Enabled ? automatic.Label : Tr("オフ"), icon: "settings")));
        if (automatic.Enabled && cards.All(card => !card.IsAutomatic)) Add(SettingsDescription(Tr("自動で選んだ試験は、同じ行事の固定登録にまとめています。")));
        Add(SettingsSectionTitle(Tr("予定を追加")));
        if (!_model.Countdown.IsConfigured) Add(SettingsDescription(Tr("学校行事を選ぶか、日付を入力して予定を追加できます。")));
        Add(SettingsGroup(SettingsRow(Tr("学校行事を選ぶ"), () => PickCountdownEvent(null), "countdown-add-school", icon: "calendar"),
            SettingsRow(Tr("自分で入力"), () => EditCountdown(new(_model.Today), "countdown"), "countdown-add-manual", icon: "document")));
        var index = 0;
        void Section(string title, bool finished)
        {
            var rows = cards.Where(card => card.IsFinished(_model.Today) == finished).Select(card => (UIElement)CountdownRow(card, "countdown-list-card-" + index++, list: true)).ToArray();
            if (rows.Length == 0) return;
            Add(SettingsSectionTitle(title)); Add(SettingsGroup(rows));
        }
        Section(Localization.IsEnglish ? Tr("今後の予定") : Tr("予定"), false); Section(Tr("終了済み"), true);
    }

    private void BuildCountdownItem()
    {
        var target = _countdownNoticeTarget;
        var card = target is null ? _model.CountdownResult.Cards.FirstOrDefault(c => c.Id == _countdownItem)
            : _model.CountdownResult.NotificationCards.FirstOrDefault(c => c.Opens(_countdownItem, target));
        if (card is null && target is not null && !_model.CountdownLoading) { _countdownNoticeMissing = true; _page = _renderedPage = "countdown"; BuildCountdownList(); return; }
        TitleText(Tr("予定の詳細"), "page-countdown-item"); Add(WrappingIconButton(Tr("カウントダウンに戻る"), "back", OpenCountdownList, "back-countdown"));
        if (card is null) { Add(Card(Text(_model.CountdownLoading ? Tr("カウントダウンを読み込み中⋯") : Tr("この予定は削除または変更されました。")))); return; }

        var plan = CountdownContent(card, list: false);
        if (card.Dates is { } dates)
        {
            if (dates.Start != dates.End)
            {
                plan.Children.Add(DataField(Tr("開始日"), CountdownDay(dates.Start)));
                plan.Children.Add(DataField(Tr("終了日"), CountdownDay(dates.End)));
            }
            if (dates.Ranges.Count > 1) for (var index = 0; index < dates.Ranges.Count; index++) plan.Children.Add(DataField(Trf($"実施区間 {index + 1}"), CountdownSpan(dates.Ranges[index])));
            if (card.Progress(_model.Today).State == CountdownProgressState.Invalid) plan.Children.Add(CountdownWarning(Tr("進捗の起点日は、開始日より前に設定してください。")));
        }
        if (card.IsAutomatic && card.Preferences.ShowsProgress) foreach (var part in CountdownOriginSummary(card.ExamProgress?.Origin)) plan.Children.Add(part);
        plan.Spacing = 8; Add(SettingsSectionTitle(Tr("予定"))); Add(Card(plan));

        var source = Panel(); source.Spacing = 8;
        if (card.Reference is { } reference)
        {
            source.Children.Add(DataField(Tr("学校行事"), Trf($"{reference.Year}年度")));
            if (card.Dates is { } published) source.Children.Add(DataField(Tr("学校公表の名称"), published.Title));
            if (card.Dates?.Title != card.Title) source.Children.Add(DataField(Tr("自分用の名称"), card.Title));
            if (_model.EventRecords.TryGetValue(reference.Year, out var saved))
            {
                AddEventChecks(source, reference.Year, saved, includeReceived: false);
            }
        }
        else if (card.IsAutomatic)
        {
            source.Children.Add(Text(Tr("このPC内で受理した試験時間割と適用済みの変更")));
            foreach (var subject in card.ClassSubjects ?? []) source.Children.Add(Text(subject));
        }
        else source.Children.Add(Text(Tr("自分で設定した予定")));
        Add(SettingsSectionTitle(Tr("出典"))); Add(Card(source));

        var settings = Panel(DataField(Tr("ホーム表示"), card.Preferences.ShowsOnHome ? Tr("オン") : Tr("オフ")), DataField(Tr("表示開始"), card.Preferences.Lookahead.Label()),
            DataField(Tr("通知設定"), card.Preferences.Notifications ? Tr("オン") : Tr("オフ"))); settings.Spacing = 8;
        if (_model.CountdownNoticeStatuses.GetValueOrDefault((card.Id, card.TargetKey)) is { } notice) settings.Children.Add(SettingsDescription(notice));
        if (card.Preferences.Notifications)
        {
            foreach (var reminder in card.Preferences.Reminders) settings.Children.Add(Text(reminder.Label));
            settings.Children.Add(SettingsDescription(CountdownPowerNote));
            settings.Children.Add(Button(Tr("Windowsの通知設定を開く"), async () =>
            { if (!await Windows.System.Launcher.LaunchUriAsync(new("ms-settings:notifications"))) await Message(Tr("通知設定を開けませんでした"), Tr("Windowsの「設定」から「システム」→「通知」を開いてください。")); }, "countdown-notification-settings"));
        }
        Add(SettingsSectionTitle(Tr("表示・通知"))); Add(Card(settings));

        if (_model.CountdownMessage is { } message) Add(Card(Text(message)));
        if (_model.EventsUpdateFor(card.Reference?.Year) is { } eventFailure) Add(Card(Text(eventFailure)));
        if (_model.Countdown.Registrations.FirstOrDefault(r => r.Id == card.Id) is { } registration)
        {
            var actions = Panel(Button(Tr("編集"), () => EditCountdown(new(registration), "countdown.item"), "countdown-edit"));
            if (card.Reference is { } picked)
            {
                actions.Children.Add(Button(Tr("学校行事を選び直す"), () => PickCountdownEvent(registration), "countdown-replace"));
                if (!_model.HasIdentifiedEvents(picked.Year)) actions.Children.Add(OperationButton(Tr("学校行事を取得"), () => _model.FetchEventsAsync(picked.Year), "countdown-fetch"));
            }
            if (_failedCountdownDeletion == card.Id)
                actions.Children.Add(Identified(CountdownWarning(Tr("予定を削除できませんでした。前の設定を保持しています。")), "countdown-delete-error"));
            actions.Children.Add(Button(Tr("削除"), async () =>
            {
                var visit = _pageVersion; var opened = _model.Countdown;
                if (await Dialog(Tr("この予定を削除しますか？"), Text(card.Title), Tr("削除"), Tr("キャンセル")) != ContentDialogResult.Primary) return;
                _failedCountdownDeletion = null;
                var deleted = await _model.DeleteCountdownAsync(card.Id, opened);
                if (visit != _pageVersion || _page != "countdown.item" || _countdownItem != card.Id || _countdownNoticeTarget != target)
                {
                    if (!deleted) _model.ReportWriteFailure(Tr("予定を削除できませんでした"));
                    return;
                }
                if (deleted) await OpenCountdownList();
                else { _failedCountdownDeletion = card.Id; Render(); }
            }, "countdown-delete"));
            Add(Card(actions));
        }
        else if (card.IsAutomatic)
        {
            var actions = Panel(Button(Tr("自動表示を設定"), () => EditCountdown(new(_model.Countdown.Automatic), "countdown.item"), "countdown-edit"));
            if (card.Availability == CountdownAvailability.MissingYear) actions.Children.Add(OperationButton(Tr("学校行事を取得"), () => _model.FetchEventsAsync(_model.Today.SchoolYear()), "countdown-fetch"));
            Add(Card(actions));
            var others = _model.CountdownResult.OtherExams.Where(exam => exam.Reference != card.Reference).ToArray();
            if (_model.Countdown.Automatic.Mode == CountdownExamMode.School && others.Length > 0)
            {
                Add(SettingsSectionTitle(Tr("ほかの試験期間")));
                Add(Card(Panel(others.Select(exam => (UIElement)Panel(Text(exam.Dates.Title), SettingsDescription(CountdownSpans(exam.Dates)))).ToArray())));
            }
        }
    }
    private static string CountdownPowerNote => Tr("アプリを閉じていても通知します。通知時刻にPCの電源が切れていて、5分以内に起動しなかった場合、その通知は表示されません。");
    private static UIElement[] CountdownOriginSummary(CountdownOrigin? origin) => origin switch
    {
        { State: CountdownOriginState.Announcement, Date: { } date } => [DataField(Tr("進捗の起点日"), Trf($"{CountdownDay(date)}・自動")), DataField(Tr("起点日の出典"), Tr("試験発表")),
            SettingsDescription(Tr("試験開始前1か月以内の「試験発表」を使用しています。"))],
        { State: CountdownOriginState.Custom, Date: { } date } => [DataField(Tr("進捗の起点日"), Trf($"{CountdownDay(date)}・カスタム")), SettingsDescription(Tr("この試験に適用"))],
        { State: CountdownOriginState.Checking } => [DataField(Tr("進捗の起点日"), Tr("学校行事を確認中"))],
        { State: CountdownOriginState.Unavailable } => [DataField(Tr("進捗の起点日"), Tr("未確定")), SettingsDescription(Tr("必要な年度の学校行事を確認できませんでした。学校行事の設定から再試行できます。"))],
        { State: CountdownOriginState.Unset } => [DataField(Tr("進捗の起点日"), Tr("未設定")), SettingsDescription(Tr("試験開始前1か月以内に「試験発表」がありません。起点日を指定できます。"))],
        _ => [DataField(Tr("進捗の起点日"), Tr("未確定")), SettingsDescription(Tr("必要な年度の学校行事を取得・確認すると、起点日が表示されます。"))]
    };
}
