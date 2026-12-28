using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Win.Platform;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private const string ServicePage = "status.service.";
    private readonly HashSet<string> _expandedIncidents = [];
    private CancellationTokenSource? _statusLifetime;
    private CancellationTokenSource? _statusExpiry;
    private bool _diagnosticsCopied;

    private bool ShowsStatus => _page == "status" || _page.StartsWith("status.", StringComparison.Ordinal);

    /// <summary>Progress concerns only the pages that show it; the others keep their controls undisturbed.</summary>
    private void StatusChanged()
    {
        if ((_page == "links" && _model.FetchingLinks && _model.Links is null) || ShowsStatus || _page is "settings" or "account" or "materials" or "events" or "notifications" or "setup" || _page.StartsWith("material.", StringComparison.Ordinal)) Render();
    }

    /// <summary>Reads the service information every three minutes while a status page is on screen.</summary>
    private void UpdateStatusVisibility()
    {
        if (!_windowActive || !ShowsStatus || _model.OfflineTest)
        {
            _statusLifetime?.Cancel(); _statusLifetime = null; _statusExpiry = null;
            return;
        }
        if (_statusLifetime is null)
        {
            var lifetime = _statusLifetime = new();
            _ = ObserveStatusAsync(lifetime);
        }
        ScheduleStatusExpiry(_statusLifetime);
    }
    private async Task ObserveStatusAsync(CancellationTokenSource lifetime)
    {
        try
        {
            // Opening the page also checks the distributed data, at most once a minute.
            _ = _model.RefreshAutomaticallyAsync();
            while (!lifetime.IsCancellationRequested)
            {
                await _model.RefreshServicesAsync();
                await Task.Delay(TimeSpan.FromMinutes(3), lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally { lifetime.Dispose(); }
    }
    /// <summary>Shows expired information as unconfirmed at the moment it expires.</summary>
    private void ScheduleStatusExpiry(CancellationTokenSource lifetime)
    {
        _statusExpiry?.Cancel(); _statusExpiry = null;
        if (_model.NextStatusExpiry is not { } next) return;
        var expiry = _statusExpiry = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _ = Invalidate();
        async Task Invalidate()
        {
            try
            {
                var wait = next - DateTimeOffset.UtcNow;
                await Task.Delay(wait <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(100) : wait < TimeSpan.FromMinutes(3) ? wait : TimeSpan.FromMinutes(3), expiry.Token);
                if (ReferenceEquals(expiry, _statusExpiry)) { _statusExpiry = null; Render(); }
            }
            catch (OperationCanceledException) { }
            finally { expiry.Dispose(); }
        }
    }

    private Brush ToneBrush(StatusTone tone) => tone switch
    {
        StatusTone.Attention => WarningBrush,
        StatusTone.Checking when !_accessibility.HighContrast => new SolidColorBrush(ReadableTextColor(Windows.UI.Color.FromArgb(255, 0x00, 0x70, 0xD0), RootGrid.ActualTheme == ElementTheme.Dark)),
        StatusTone.Unavailable when !_accessibility.HighContrast => new SolidColorBrush(ReadableTextColor(Windows.UI.Color.FromArgb(255, 0xDC, 0x26, 0x26), RootGrid.ActualTheme == ElementTheme.Dark)),
        StatusTone.Good when !_accessibility.HighContrast => new SolidColorBrush(ReadableTextColor(Windows.UI.Color.FromArgb(255, 0x16, 0xA3, 0x4A), RootGrid.ActualTheme == ElementTheme.Dark)),
        _ => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
    };
    private static string ToneIcon(StatusTone tone) => tone switch
    { StatusTone.Good => "good", StatusTone.Checking => "refresh", StatusTone.Unknown => "question", StatusTone.Unavailable => "unavailable", StatusTone.Attention => "warning", _ => "neutral" };
    /// <summary>A status always has its words next to the icon, so the color is never the only sign.</summary>
    private Grid StatusLabel(StatusPresentation status, string? id = null, string? title = null)
    {
        var icon = FluentIcon(ToneIcon(status.Tone), 16); icon.Foreground = ToneBrush(status.Tone); icon.VerticalAlignment = VerticalAlignment.Center;
        var text = Text(status.Title); text.Foreground = ToneBrush(status.Tone);
        if (id is not null) AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetName(text, title is null ? status.Title : Trf($"{title}、{status.Title}"));
        return IconAndText(icon, text);
    }
    private static Grid IconAndText(FrameworkElement icon, TextBlock text)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(icon); row.Children.Add(text);
        return row;
    }
    private StackPanel StatusField(string title, StatusPresentation status, string id, string? note = null)
    {
        var field = Panel(Text(title, 15), StatusLabel(status, id, title)); field.Spacing = 4; field.Padding = new Thickness(12);
        if (status.Detail is { } detail) field.Children.Add(SettingsDescription(detail));
        if (note is not null) field.Children.Add(SettingsDescription(note));
        return field;
    }
    private Button StatusRow(string title, StatusPresentation status, string page, string id) =>
        SettingsRow(title, () => OpenPage(page), id, status.Title, icon: ToneIcon(status.Tone), tone: ToneBrush(status.Tone));
    private Button SharedStatusRow(DataSet kind, string id)
    {
        var status = kind == DataSet.Links ? _model.LinksStatus : _model.SharedStatus(kind);
        return SettingsRow(AppViewModel.DataSetTitle(kind), () => SharedDetails(kind), id, status.Title,
            icon: ToneIcon(status.Tone), tone: ToneBrush(status.Tone));
    }
    private void BackToStatus() => Add(WrappingIconButton(Tr("ステータスに戻る"), "back", () => OpenPage("status"), "back-status"));
    private HyperlinkButton StatusPageLink() => new() { Content = Tr("公開ステータスページ"), NavigateUri = PublicMonitoring.Page };

    private void BuildPublicStatus()
    {
        TitleText(Tr("ステータス"), "page-status"); BackToSettings();
        var events = _model.StatusYear is { } year ? _model.EventsStatus(year) : new StatusPresentation(Tr("学校年度を確認してください"), StatusTone.Attention);
        var summary = Panel(StatusField(Tr("利用中のデータの確認状況"), _model.DataSummary, "status-data-summary"));
        foreach (var service in _model.ServiceWarnings) summary.Children.Add(SettingsDescription(Trf($"{service}の稼働状況を確認してください。")));
        AddStatusCheck(summary);
        Add(Card(summary));

        Add(SettingsSectionTitle(Tr("配信データ")));
        Add(SettingsGroup(StatusRow(Tr("学校行事"), events, "status.events", "status-events"),
            SharedStatusRow(DataSet.Links, "status-links"),
            SharedStatusRow(DataSet.Syllabus, "status-syllabus"),
            SharedStatusRow(DataSet.Times, "status-times"),
            SharedStatusRow(DataSet.Mapping, "status-mappings"),
            SettingsRow(Tr("リンク・シラバス・授業時刻"), () => OpenPage("account"), "status-account", icon: "download")));
        Add(SettingsGroup(StatusRow(Tr("時間割ファイル"), _model.FileSummary, "materials", "status-files")));

        Add(SettingsSectionTitle(Tr("サービス稼働状況")));
        Add(SettingsGroup(AppViewModel.StatusServices.Select(entry =>
            StatusRow(entry.Title, _model.ServiceStatus(entry.Service), ServicePage + entry.Service, "status-service-" + entry.Service)).Cast<UIElement>().ToArray()));
        Add(StatusPageLink());
        if (_model.MonitoringCheckedAt is { } at) Add(SettingsDescription(Trf($"稼働情報の取得  {DisplayDateTime(at)}")));
        if (_model.ServicesChecking) Add(SettingsDescription(Tr("稼働状況を確認中⋯")));
        if (_model.MonitoringFailed) Add(ScheduleWarning(Tr("稼働情報を取得できませんでした。サービスの停止を示すものではありません。")));

        Add(SettingsSectionTitle(Tr("このPC")));
        var network = StatusPresentation.Network(WindowsNetwork.Current()); var storage = _model.StorageStatus;
        var device = new List<UIElement>();
        // In the normal case these two are on the diagnostics page only.
        if (network.NeedsAttention) device.Add(StatusField(Tr("ネットワーク"), network, "status-device-network"));
        if (storage.NeedsAttention) device.Add(StatusField(Tr("ローカル保存データ"), storage, "status-device-storage"));
        device.Add(StatusRow(Tr("バックグラウンド更新"), BackgroundStatus(), "notifications", "status-background-refresh"));
        device.Add(SettingsRow(Tr("診断"), () => { _diagnosticsCopied = false; return OpenPage("status.diagnostics"); }, "status-diagnostics", icon: "info"));
        Add(SettingsGroup(device.ToArray()));
    }
    private StatusPresentation BackgroundStatus() => _model.AutomaticRefreshPaused ? new(Tr("自動確認を一時停止中"), StatusTone.Neutral)
        : !_model.Preferences.KeepInTray ? new(Tr("アプリを開いている間だけ確認"), StatusTone.Neutral)
        : _desktop?.TrayAvailable == true ? new(Tr("ウィンドウを閉じた後も確認"), StatusTone.Good) : new(Tr("通知領域に常駐できません"), StatusTone.Attention);

    /// <summary>「更新状況を確認」 with its progress or latest result. Both stay after leaving the page.</summary>
    private void AddStatusCheck(StackPanel panel)
    {
        var check = WrappingIconButton(Tr("更新状況を確認"), "refresh", _model.CheckStatusAsync, "status-check");
        check.IsEnabled = !_model.StatusChecking && !_model.Locked && _model.PreferencesReady;
        panel.Children.Add(check);
        if (_model.StatusChecking)
        {
            panel.Children.Add(CheckProgress(Tr("更新状況を確認中⋯"), "status-check-progress"));
            if (_model.StatusFiles is { Kinds.Count: > 0 } files) AddFileCheck(panel, files, "status-file-check", cancellable: false);
            var stop = Button(Tr("中止"), () => { _model.CancelStatusCheck(); return Task.CompletedTask; }, "status-check-cancel");
            stop.IsEnabled = !_model.StatusCheckStopping; panel.Children.Add(stop);
        }
        else if (_model.StatusResult is { } result)
        {
            var answer = Panel(StatusLabel(new(result.Headline, result.Tone), "status-check-result")); answer.Spacing = 4;
            foreach (var line in result.Details) answer.Children.Add(SettingsDescription(line));
            answer.Children.Add(SettingsDescription(Trf($"{DisplayDateTime(result.FinishedAt)}に完了")));
            panel.Children.Add(answer);
        }
    }
    private static Grid CheckProgress(string title, string id)
    {
        var text = Text(title); AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        return IconAndText(new ProgressRing { IsActive = true, Width = 18, Height = 18 }, text);
    }
    /// <summary>The progress or the result of one check of timetable files.</summary>
    private void AddFileCheck(StackPanel panel, FileCheckRun run, string id, bool cancellable = true)
    {
        if (!run.Finished)
        {
            panel.Children.Add(CheckProgress(run.ProgressTitle, id + "-progress"));
            if (run.ProgressDetail is { } detail) panel.Children.Add(SettingsDescription(detail));
            if (cancellable) panel.Children.Add(Button(Tr("確認を中止"), () => { _model.CancelFileCheck(run); return Task.CompletedTask; }, id + "-cancel"));
        }
        else if (run.ResultMessage is { } message)
        {
            panel.Children.Add(StatusLabel(new(message, run.ResultTone), id + "-result"));
            if (run.FinishedAt is { } at) panel.Children.Add(SettingsDescription(Trf($"{DisplayDateTime(at)}に完了")));
        }
    }

    /// <summary>The year's own PDF on the school's site, or a line that says there is none. Another year's PDF is never offered in its place.</summary>
    private static UIElement EventsSourceLink(EventSourcePresentation source) => source.OfficialSource is { } original
        ? Identified(new HyperlinkButton { Content = Tr("学校の元PDFを見る"), NavigateUri = original }, "events-source-link")
        : Identified(SettingsDescription(Tr("この年度の元PDFへのリンクはありません。")), "events-no-source-link");

    private void BuildEventsStatus()
    {
        TitleText(Tr("学校行事の確認状況"), "page-status-events"); BackToStatus();
        if (_model.StatusYear is not { } year)
        {
            Add(ScheduleWarning(Tr("学校年度を確認してください")));
            Add(Button(Tr("学校行事を開く"), () => OpenPage("events"), "status-open-events"));
            return;
        }
        var source = _model.EventsSource(year);
        var current = Panel(StatusField(Tr("学校行事"), _model.EventsStatus(year), "status-events-detail", Trf($"{year}年度")));
        if (source is { UpdateWaiting: true } or { ComparisonEnded: true }) current.Children.Add(EventsSourceLink(source));
        Add(Card(current));
        if (_model.EventRecords.TryGetValue(year, out var saved))
        {
            var times = Panel(SettingsSectionTitle(Tr("日時")));
            AddEventTimes(times, saved);
            Add(Card(times));
        }
        var evidence = Panel(SettingsSectionTitle(Tr("照合結果")));
        if (source is not null)
        {
            // While waiting, the message is already in the row above; it is shown once.
            evidence.Children.Add(DataField(Tr("元PDFの確認"), source.UpdateWaiting ? Tr("更新待ち") : source.Message));
            if (source is { LastSuccessfulMessage: { } previous, LastSuccessAt: { } at })
            { evidence.Children.Add(DataField(Tr("最終成功の結果"), previous)); evidence.Children.Add(DataField(Tr("元資料の最終確認"), DisplayDateTime(at))); }
        }
        evidence.Children.Add(StatusField(Tr("行事の内容レビュー"), _model.EventsReview(year), "status-events-review",
            _model.EventsReviewedAt(year) is { } reviewed ? Trf($"最終レビュー  {DisplayDateTime(reviewed)}") : null));
        evidence.Children.Add(StatusField(Tr("このPCに保存した行事"), _model.EventsRevision(year), "status-events-revision"));
        Add(Card(evidence));
        Add(SettingsGroup(SettingsRow(Tr("学校行事を開く"), () => OpenPage("events"), "status-open-events", icon: "calendar")));
    }

    private void BuildServiceStatus(PublicService service)
    {
        var (_, title, features) = AppViewModel.StatusServices.First(entry => entry.Service == service);
        TitleText(title, "page-status-service"); BackToStatus();
        var retained = _model.RetainedMonitor(service);
        var current = Panel(StatusField(title, _model.ServiceStatus(service), "status-monitor-current",
            retained is { } latest ? Trf($"このサービスの取得・確認  {DisplayDateTime(latest.ReceivedAt)}") : null));
        if (_model.ServicesChecking) current.Children.Add(CheckProgress(Tr("稼働状況を確認中⋯"), "status-service-progress"));
        if (_model.MonitoringFailed) current.Children.Add(ScheduleWarning(Tr("情報を更新できませんでした。現在の状況は未確認です。")));
        var refresh = WrappingIconButton(Tr("稼働状況を更新"), "refresh", _model.RefreshServicesAsync, "status-service-refresh");
        refresh.IsEnabled = !_model.ServicesChecking && !_model.OfflineTest;
        current.Children.Add(refresh); current.Children.Add(StatusPageLink());
        Add(Card(current));

        Add(SettingsSectionTitle(Tr("機能別の状態")));
        Add(SettingsGroup(features.Select(feature => StatusField(feature.Title, _model.FeatureStatus(service, feature.Id), "status-functional-" + feature.Id,
            _model.FeatureCheckedAt(service, feature.Id) is { } at ? Trf($"最終確認：{DisplayDateTime(at)}") : null)).Cast<UIElement>().ToArray()));
        if (retained is not { Monitor: var monitor })
        {
            Add(Card(SettingsDescription(Tr("このサービスの監視結果はまだ確認できていません。")))); return;
        }
        var result = Panel(SettingsSectionTitle(Tr("取得した監視結果")));
        if (!_model.HasCurrentMonitor(service)) result.Children.Add(SettingsDescription(Tr("以下は前回取得した情報です。現在の状態とは異なる場合があります。")));
        result.Children.Add(StatusLabel(StatusPresentation.Monitor(monitor.State)));
        if (monitor.Availability is { } availability)
            result.Children.Add(DataField(Tr("公開ページの稼働率"), (availability * 100).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + "%"));
        if (monitor.History.Count > 0) result.Children.Add(DataField(Tr("履歴の対象期間"), DateText.Period(monitor.History[0].Date, monitor.History[^1].Date)));
        Add(Card(result));
        if (monitor.History.Count > 0)
        {
            var days = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 27, ItemHeight = 32 };
            foreach (var day in monitor.History) days.Children.Add(HistoryDay(day));
            Add(Card(Panel(SettingsSectionTitle(Tr("日別の稼働履歴")), days,
                SettingsDescription(Tr("古い日付から順に表示しています。日付を選ぶと、その日の状態を確認できます。灰色は監視対象外または未確認です。")))));
        }
        var incidents = Panel(SettingsSectionTitle(Tr("障害情報")));
        if (monitor.Incidents.Count == 0) incidents.Children.Add(SettingsDescription(Tr("取得した情報に、このサービスの障害報告はありません。")));
        foreach (var incident in monitor.Incidents) incidents.Children.Add(IncidentReport(service, incident));
        Add(Card(incidents));
    }
    private Button HistoryDay(PublicMonitorDay day)
    {
        var status = StatusPresentation.MonitorHistory(day.State); var date = DateText.FullWithWeekday(day.Date);
        var details = Panel(Text(date, 16), StatusLabel(status, "status-monitor-day-detail"),
            DataField(Tr("停止時間"), StatusPresentation.Duration(day.Downtime)), DataField(Tr("メンテナンス時間"), StatusPresentation.Duration(day.Maintenance)));
        details.MinWidth = 220;
        var button = new Button
        {
            Width = 24, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(4),
            Content = new Border { Width = 16, Height = 20, CornerRadius = new CornerRadius(3), Background = ToneBrush(status.Tone) },
            Flyout = new Flyout { Content = details }
        };
        AutomationProperties.SetAutomationId(button, "status-monitor-day-" + day.Date.Iso());
        AutomationProperties.SetName(button, Trf($"{date}：{status.Title}"));
        var cell = (Border)button.Content;
        var mark = FluentIcon(ToneIcon(status.Tone), 12);
        mark.Foreground = (Brush)Application.Current.Resources["ShellBackgroundBrush"];
        cell.Child = mark;
        cell.BorderBrush = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        button.Flyout.Opened += (_, _) => cell.BorderThickness = new Thickness(2);
        button.Flyout.Closed += (_, _) => cell.BorderThickness = new Thickness(0);
        ToolTipService.SetToolTip(button, date + "\n" + status.Title + "\n" +
            Tr("停止時間") + " " + StatusPresentation.Duration(day.Downtime) + "\n" +
            Tr("メンテナンス時間") + " " + StatusPresentation.Duration(day.Maintenance));
        return button;
    }
    private Expander IncidentReport(PublicService service, PublicMonitorIncident incident)
    {
        var title = StatusPresentation.IncidentText(incident.Title);
        var state = incident.Resolved ? new StatusPresentation(Tr("解決済み"), StatusTone.Good)
            : incident.State == "downtime" ? new(Tr("停止中"), StatusTone.Unavailable) : new(Tr("詳細を確認"), StatusTone.Unknown);
        var content = Panel();
        if (incident.StartedAt is { } start) content.Children.Add(DataField(Tr("開始"), DisplayDateTime(start)));
        foreach (var update in incident.Updates) content.Children.Add(DataField(DisplayDateTime(update.PublishedAt), StatusPresentation.IncidentText(update.Message)));
        var heading = Text(title); heading.IsTextSelectionEnabled = false;
        var key = service + ":" + incident.StartedAt?.ToUnixTimeSeconds() + ":" + incident.Title;
        var header = Panel(heading, StatusLabel(state)); header.Spacing = 4; header.Padding = new Thickness(0, 8, 0, 8);
        var report = new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = header, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = _expandedIncidents.Contains(key) };
        report.Expanding += (_, _) => _expandedIncidents.Add(key); report.Collapsed += (_, _) => _expandedIncidents.Remove(key);
        AutomationProperties.SetName(report, Trf($"{title}、{state.Title}"));
        return report;
    }

    private void BuildDiagnostics()
    {
        TitleText(Tr("診断"), "page-status-diagnostics"); BackToStatus();
        Add(SettingsGroup(StatusField(Tr("ネットワーク"), StatusPresentation.Network(WindowsNetwork.Current()), "status-diagnostics-network"),
            StatusField(Tr("ローカル保存データ"), _model.StorageStatus, "status-diagnostics-storage")));
        var copy = Panel(WrappingIconButton(Tr("ファイル更新の記録をコピー"), "copy", () =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage(); data.SetText(_model.FileReport());
            // The record stays on this PC: neither the clipboard history nor other devices receive it.
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, new() { IsAllowedInHistory = false, IsRoamable = false });
            _diagnosticsCopied = true; Render(); return Task.CompletedTask;
        }, "copy-file-report"));
        if (_diagnosticsCopied) copy.Children.Add(SettingsDescription(Tr("ファイル更新の記録をコピーしました。")));
        copy.Children.Add(SettingsDescription(Tr("ファイル更新の処理記録だけをコピーします。ファイル名・本文・認証情報は含めず、自動送信もしません。")));
        Add(Card(copy));
    }
}
