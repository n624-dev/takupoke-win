using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Takupoke.Infrastructure.Api;
using Takupoke.Core;
using Takupoke.Win.ViewModels;
using Takupoke.Win.Platform;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private void BuildSettings()
    {
        TitleText(Tr("設定"), "page-settings");
        var summary = _model.DataSummary;
        Add(SettingsSectionTitle(Tr("ステータス")));
        var serviceWarning = _model.ServiceWarnings is { Count: > 0 } warnings ? Trf($"{string.Join(Tr("・"), warnings)}の稼働状況を確認してください。") : null;
        var status = SettingsRow(summary.Title, () => OpenPage("status"), "settings-status", Tr("利用中のデータ"),
            serviceWarning,
            summary.NeedsAttention ? "warning" : ToneIcon(summary.Tone), ToneBrush(summary.Tone));
        AutomationProperties.SetName(status, Trf($"ステータス、{summary.Title}、利用中のデータ"));
        if (serviceWarning is not null) AutomationProperties.SetHelpText(status, serviceWarning);
        Add(SettingsGroup(status));
        var update = Enum.GetValues<DataSet>().Any(kind => _model.HasData(kind) && _model.Revisions.GetValueOrDefault(kind)?.Changed == true);
        var failed = _model.SharedCheckFailed || _model.SharedUpdateMessage is not null || _model.DamagedData.Count > 0;
        Add(SettingsSectionTitle(Tr("データ")));
        Add(SettingsGroup(
            SettingsRow(Tr("時間割ファイル"), () => OpenPage("materials"), "settings-materials"),
            SettingsRow(Tr("学校行事"), () => OpenPage("events"), "settings-events"),
            SettingsRow(Tr("リンク・名称・授業時刻"), () => OpenPage("account"), "settings-account",
                update ? Tr("更新あり") : failed ? Tr("要確認") : null, icon: !update && failed ? "warning" : "download-circle", tone: update || failed ? WarningBrush : null)));
        var initialMainColor = _model.Preferences.MainColor;
        var mainColor = PreferenceControl(new ComboBox { MinWidth = 155 });
        foreach (var key in UserPreferences.MainColors) mainColor.Items.Add(new ComboBoxItem { Content = UserPreferences.MainColorLabel(key), Tag = key });
        mainColor.SelectedIndex = UserPreferences.MainColors.ToList().IndexOf(initialMainColor);
        var observedMainColor = initialMainColor;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(mainColor, "main-color");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mainColor, Tr("メインカラー"));
        mainColor.SelectionChanged += async (_, _) =>
        {
            // Track actual selection changes before awaiting a serialized save.
            // Returning to the original color remains an edit while a save or
            // notification check is pending; initial/duplicate events are ignored.
            if (mainColor.SelectedItem is ComboBoxItem { Tag: string value }
                && value != observedMainColor && mainColor.IsLoaded)
            {
                observedMainColor = value;
                await _model.SavePreferencesAsync(current => current with { MainColor = value });
            }
        };
        var language = PreferenceControl(new ComboBox { MinWidth = 155 });
        foreach (var key in UserPreferences.Languages) language.Items.Add(new ComboBoxItem { Content = UserPreferences.LanguageLabel(key), Tag = key });
        language.SelectedIndex = UserPreferences.Languages.ToList().IndexOf(_model.Preferences.Language);
        AutomationProperties.SetAutomationId(language, "display-language");
        BindPreferenceSelection(language, _model.Preferences.Language,
            () => language.SelectedItem is ComboBoxItem { Tag: string value } ? (true, value) : (false, ""),
            (current, value) => current with { Language = value });
        var opening = PreferenceControl(new ComboBox { MinWidth = 155, ItemsSource = new[] { Tr("デフォルトのブラウザ"), Tr("アプリ内で開く") }, SelectedIndex = _model.Preferences.OpeningMode == LinkOpeningMode.External ? 0 : 1 });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(opening, "link-opening-mode");
        BindPreferenceSelection(opening, opening.SelectedIndex,
            () => (opening.SelectedIndex is >= 0 and <= 1, opening.SelectedIndex),
            (current, value) => current with { OpeningMode = value == 0 ? LinkOpeningMode.External : LinkOpeningMode.InApp });
        var department = PreferenceControl(new ComboBox { MinWidth = 155 });
        department.Items.Add(new ComboBoxItem { Content = Tr("学科を選択しない"), Tag = "" });
        foreach (var (id, name) in SyllabusLookup.Departments) department.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        department.SelectedIndex = 1 + SyllabusLookup.Departments.ToList().FindIndex(item => item.Id == _model.Preferences.SyllabusDepartment);
        AutomationProperties.SetAutomationId(department, "syllabus-department");
        BindPreferenceSelection(department, _model.Preferences.SyllabusDepartment,
            () => department.SelectedItem is ComboBoxItem { Tag: string id } ? (true, id) : (false, ""),
            (current, value) => current with { SyllabusDepartment = value });
        Add(SettingsSectionTitle(Tr("時間割・学習")));
        Add(SettingsGroup(
            SettingsRow(Tr("クラス"), ChooseClasses, "settings-class", _model.Preferences.SelectedClasses.Length == 0 ? Tr("未選択") : string.Join(Tr("・"), _model.Preferences.SelectedClasses.Select(ClassSelection.Display))),
            SettingsRow(Tr("カウントダウン"), OpenCountdownList, "settings-countdown", icon: "clock"),
            SettingsRow(Tr("個人予定"), () => { _personalError = null; return OpenPage("personal"); }, "settings-personal", _model.PersonalStorage == PersonalCalendarStorage.Unavailable || _model.PersonalFailures.Count > 0 ? Tr("要確認") : null, icon: "person"),
            SettingField(Tr("シラバスの学科"), department)));
        Add(SettingsSectionTitle(Tr("PDFの復旧"))); Add(PdfRecoverySetting());
        Add(SettingsSectionTitle(Tr("アプリ設定")));
        Add(SettingsGroup(
            SettingsRow(Tr("通知・バックグラウンド"), () => OpenPage("notifications"), "settings-notifications"),
            SettingField(Tr("メインカラー"), mainColor), SettingField(Tr("リンクの開き方"), opening), SettingField(Tr("表示言語"), language)));
        Add(SettingsSectionTitle(Tr("サポート")));
        Add(SettingsGroup(SettingsRow(Tr("初期設定"), InitialSetup, "settings-setup"),
            SettingsRow(Tr("使い方"), () => OpenPage("help"), "settings-help"),
            SettingsRow(Tr("このアプリについて"), () => OpenPage("about"), "settings-about")));
        var storage = Panel(Text(_model.Root));
        if (_model.RootMigrationMessage is { } migration) storage.Children.Add(Text(Tr(migration)));
        Add(new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("データの保存先"), Content = storage, HorizontalAlignment = HorizontalAlignment.Stretch });
    }
    private static TextBlock SettingsSectionTitle(string title)
    {
        var text = Text(title, 18); text.FontWeight = FontWeights.SemiBold; return text;
    }
    private static TextBlock SettingsDescription(string value)
    {
        var text = Text(value, 13);
        text.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        return text;
    }
    private static Border SettingsGroup(params UIElement[] rows)
    { var panel = Panel(rows); panel.Spacing = 4; var card = Card(panel); card.Padding = new Thickness(8); return card; }
    private Button SettingsRow(string label, Func<Task> action, string id, string? value = null, string? description = null, string? icon = null, Brush? tone = null, string? valueId = null)
    {
        var button = Button(label, action, id);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(12); button.MinHeight = 56;
        button.BorderThickness = new Thickness(0); button.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        AutomationProperties.SetName(button, label + (value is null ? "" : Trf($"、{value}")));
        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var symbol = FluentIcon(icon ?? id switch
        {
            "settings-materials" => "folder", "settings-events" => "calendar", "settings-account" => "download-circle", "settings-class" => "people",
            "settings-notifications" => "bell", "settings-setup" => "settings", "settings-help" => "help", "settings-about" => "info",
            "about-contact" => "person", "about-releases" => "download", _ => "document"
        });
        if (id is "settings-materials" or "settings-events" or "settings-account") symbol.Foreground = ActionBrush;
        symbol.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(symbol);
        var heading = Text(label, 15); heading.FontWeight = FontWeights.SemiBold;
        var content = Panel(heading); content.Spacing = 4;
        heading.IsTextSelectionEnabled = false;
        if (description is not null && id != "settings-status") content.Children.Add(SettingsDescription(description));
        if (value is not null)
        {
            var state = SettingsDescription(value);
            state.IsTextSelectionEnabled = false;
            if (valueId is not null)
            {
                AutomationProperties.SetAutomationId(state, valueId);
                AutomationProperties.SetName(state, value);
                AutomationProperties.SetAccessibilityView(state, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Control);
            }
            if (id == "settings-class" || valueId is not null)
            {
                content.Children.Clear();
                content.Children.Add(FieldColumns(heading, state));
            }
            else content.Children.Add(state);
            if (tone is not null)
            {
                if (id == "settings-status") heading.Foreground = symbol.Foreground = tone;
                else if (id == "settings-account" && icon == "download-circle") state.Foreground = tone;
                else state.Foreground = symbol.Foreground = tone;
            }
        }
        if (description is not null && id == "settings-status") content.Children.Add(SettingsDescription(description));
        foreach (var text in content.Children.OfType<TextBlock>()) text.IsTextSelectionEnabled = false;
        Grid.SetColumn(content, 1); row.Children.Add(content);
        var arrow = FluentIcon("chevron-right", 14); arrow.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(arrow, 2); row.Children.Add(arrow);
        button.Content = row; return button;
    }
    /// <summary>States its position in the app's language; the control's own words follow Windows.</summary>
    private static ToggleSwitch Switch(string header, bool value, bool enabled = true) =>
        new() { Header = header, IsOn = value, IsEnabled = enabled, OnContent = Tr("オン"), OffContent = Tr("オフ") };
    private static StackPanel SettingField(string label, Control control)
    {
        var row = Panel(Text(label, 15), SettingInput(control)); row.Padding = new Thickness(12); row.Spacing = 8;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        control.MaxWidth = 420;
        AutomationProperties.SetName(control, label);
        return row;
    }
    private static Grid SettingInput(Control control)
    {
        // Constrain the input column, rather than centering a MaxWidth control
        // in the full card. The column also shrinks with a narrow window.
        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 420 });
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.Children.Add(control);
        return row;
    }
    private string? _eventsYearTextDraft;
    private void BuildMaterials()
    {
        TitleText(Tr("時間割ファイル"), "page-materials"); BackToSettings();
        var stop = Button(Tr("自動確認を中止"), () => { _model.SuspendAutomaticRefresh(); Render(); return Task.CompletedTask; }, "suspend-automatic-refresh");
        stop.IsEnabled = !_model.AutomaticRefreshPaused;
        var updates = Panel(SettingsSectionTitle(Tr("資料の更新確認")),
            MaterialButton(Tr("選択したファイルの更新を確認"), _model.CheckFilesAsync, "refresh-materials"));
        if (_model.FileCheck is { } check) AddFileCheck(updates, check, "file-check");
        updates.Children.Add(stop);
        if (_model.AutomaticRefreshPaused)
        {
            var paused = SettingsDescription(Tr("自動確認を中止中です。手動確認、資料の選択・再取得・再解析、アプリへの復帰で再開します。"));
            AutomationProperties.SetAutomationId(paused, "automatic-refresh-paused"); updates.Children.Add(paused);
        }
        Add(Card(updates));
        foreach (var kind in Enum.GetValues<MaterialKind>()) Add(MaterialCard(kind));
        var year = PreferenceControl(new TextBox { Header = Tr("学校年度"), Text = _schoolYearDraft ?? _model.Preferences.DefaultSchoolYear ?? "", PlaceholderText = Trf($"{_model.Today.SchoolYear()}（自動）"), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch });
        AutomationProperties.SetAutomationId(year, "materials-school-year");
        year.TextChanged += (_, _) => SetSchoolYearDraft(year.Text);
        var saveYear = Button(Tr("年度を保存"), async () =>
        {
            if (ChangeNormalizer.EffectiveSchoolYear(year.Text, _model.Today) is null) { await Message(Tr("年度を確認してください"), Tr("1900〜9998の学校年度を入力してください。")); return; }
            var selectedYear = year.Text.Trim();
            await SaveSchoolYearAsync(selectedYear);
        });
        Add(Card(Panel(SettingsSectionTitle(Tr("年のない変更日を補完")), SettingsDescription(Tr("空欄は現在の年度。1〜3月は翌年扱い。変更後は再解析してください。")), SettingInput(year), saveYear)));
    }
    private void BuildEventsSettings()
    {
        TitleText(Tr("学校行事"), "page-events"); BackToSettings();
        var input = OperationControl(new TextBox { Text = _eventsYearTextDraft ?? "" });
        var label = Text(Tr("学校年度（空欄なら現在の学校年度）"));
        AutomationProperties.SetName(input, label.Text);
        AutomationProperties.SetAutomationId(input, "events-school-year");
        var details = Panel();
        int? selectedYear = null;
        var fetch = OperationButton("", () => selectedYear is { } year ? _model.FetchEventsAsync(year) : Task.CompletedTask, "fetch-events");
        int? SelectedYear()
        {
            var text = input.Text.Trim();
            if (text.Length == 0) return _model.Today.SchoolYear();
            return text.Length == 4 && int.TryParse(text, out var year) && year is >= 1900 and <= 9998 ? year : null;
        }
        void ShowYear()
        {
            details.Children.Clear();
            selectedYear = SelectedYear();
            if (selectedYear is not { } year)
            {
                details.Children.Add(ScheduleWarning(Tr("西暦1900〜9998の学校年度を入力してください。")));
                fetch.Visibility = Visibility.Collapsed;
                return;
            }
            var damaged = _model.EventReadFailed(year);
            var saved = _model.EventRecords.GetValueOrDefault(year);
            var action = damaged ? Tr("学校行事を再取得") : saved is null ? Tr("学校行事を取得") : Tr("学校行事の更新を確認");
            fetch.Visibility = Visibility.Visible;
            var caption = Text(action); caption.IsTextSelectionEnabled = false; fetch.Content = caption;
            AutomationProperties.SetName(fetch, action);
            if (damaged)
            {
                details.Children.Add(ScheduleWarning(Tr("再取得が必要")));
                details.Children.Add(SettingsDescription(Tr("保存した学校行事を読み込めませんでした。")));
            }
            else if (saved is null) details.Children.Add(SettingsDescription(_model.EventsChecking(year) ? Tr("確認中") : Tr("未取得")));
            else
            {
                var source = _model.EventsSource(year);
                var state = _model.EventsChecking(year) || source?.Evidence == EventSourceEvidence.Checking ? Tr("確認中")
                    : source?.UpdateWaiting == true ? Tr("更新待ち") : Tr("取得済み");
                var lastCheck = Trf($"最終確認：{DisplayDateTime(saved.FetchedAt)}");
                var row = SettingsRow(Trf($"{year}年度"), () => EventDetails(year), "events-details-" + year, state,
                    icon: "calendar", tone: source?.UpdateWaiting == true ? WarningBrush : null);
                details.Children.Add(row);
                details.Children.Add(SettingsDescription(lastCheck));
                if (!_model.ChecksEventsAutomatically(year)) details.Children.Add(SettingsDescription(Tr("この年度の自動確認は終了しました。必要なときは手動で更新できます。")));
                if (source is null) details.Children.Add(SettingsDescription(Tr("元PDFの更新状況は未確認です。")));
                else
                {
                    if (source.Warning is { } warning) details.Children.Add(ScheduleWarning(warning));
                    else if (source.UpdateWaiting || source.ComparisonEnded || source.Evidence == EventSourceEvidence.Unknown)
                        details.Children.Add(SettingsDescription(source.Message));
                    if (source.UpdateWaiting || source.ComparisonEnded) details.Children.Add(EventsSourceLink(source));
                }
            }
            if (_model.EventsUpdateFor(year) is { } eventFailure)
                details.Children.Add(ScheduleWarning(saved is null ? Tr("学校行事を取得できませんでした。") : eventFailure));
        }
        input.TextChanged += (_, _) => { _eventsYearTextDraft = input.Text; ShowYear(); };
        ShowYear();
        Add(Card(Panel(label, SettingInput(input), details, fetch)));
        _formPage = _page;
        _formRefresh = ShowYear;
    }
    private void BuildNotificationSettings()
    {
        TitleText(Tr("通知・バックグラウンド"), "page-notifications"); BackToSettings();
        var changes = PreferenceControl(Switch(Tr("時間割変更"), _model.Preferences.NotifyChanges));
        BindPreferenceToggle(changes, current => current.NotifyChanges, (current, enabled) => current with { NotifyChanges = enabled, NotificationsSetupCompleted = true });
        var special = PreferenceControl(Switch(Tr("試験・返却"), _model.Preferences.NotifySpecials));
        BindPreferenceToggle(special, current => current.NotifySpecials, (current, enabled) => current with { NotifySpecials = enabled, NotificationsSetupCompleted = true });
        Add(Card(Panel(changes, special)));
        Add(Card(Panel(SettingsSectionTitle(Tr("通知の状態")), SettingsDescription(_model.NotificationStatus))));
        if (_model.PlatformPreferenceMessage is { } platformWarning) Add(Card(SettingsDescription(platformWarning)));
        Add(SettingsSectionTitle(Tr("バックグラウンド")));
        var tray = Switch(Tr("通知領域に常駐"), _model.Preferences.KeepInTray, _desktop is not null);
        BindPreferenceToggle(tray, current => current.KeepInTray, (current, enabled) => current with { KeepInTray = enabled },
            value => { _desktop?.SetTray(value.KeepInTray); return Task.CompletedTask; });
        var startup = Switch(Tr("Windowsへのサインイン時に起動"), _model.Preferences.AutoStart, !_model.OfflineTest);
        BindPreferenceToggle(startup, current => current.AutoStart, (current, enabled) => current with { AutoStart = enabled },
            value => DesktopIntegration.SetAutoStartAsync(value.AutoStart));
        Add(Card(Panel(tray, startup)));
        Add(Button(Tr("アプリを完全に終了"), () => { _exitRequested = true; Close(); return Task.CompletedTask; }));
    }
    private void BuildAbout()
    {
        TitleText(Tr("このアプリについて"), "page-about"); BackToSettings();
        var version = System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? Tr("開発版");
        Add(Card(Panel(SettingsSectionTitle(Tr("たくポケ")), Text(Tr("香川高専詫間キャンパスの学生向けに個人が開発・運営する非公式アプリです。")),
            SettingsDescription(Trf($"バージョン：{version}\nビルド：{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "—"}")))));
        Add(SettingsSectionTitle(Tr("規約・プライバシー")));
        Add(SettingsGroup(
            SettingsRow(Tr("利用規約"), () => ShowProductDocument(Tr("利用規約"), Path.Combine("Legal", "terms.txt")), "about-terms"),
            SettingsRow(Tr("プライバシーポリシー"), () => ShowProductDocument(Tr("プライバシーポリシー"), Path.Combine("Legal", "privacy.txt")), "about-privacy"),
            SettingsRow(Tr("たくにん利用規約"), () => OpenBrowser(new("https://takuma-gakunin.n624.jp/terms"), Tr("たくにん利用規約")), "about-takunin-terms"),
            SettingsRow(Tr("たくにんプライバシーポリシー"), () => OpenBrowser(new("https://takuma-gakunin.n624.jp/privacy"), Tr("たくにんプライバシーポリシー")), "about-takunin-privacy")));
        Add(SettingsSectionTitle(Tr("ライセンス")));
        Add(SettingsGroup(SettingsRow(Tr("依存ライブラリのライセンス"), () => OpenPage("licenses"), "about-licenses")));
        Add(SettingsSectionTitle(Tr("問い合わせ・配布")));
        Add(SettingsGroup(
            SettingsRow(Tr("ソースコード"), () => OpenBrowser(new("https://github.com/n624-dev/takupoke-win"), Tr("ソースコード")), "about-source"),
            SettingsRow(Tr("問い合わせ"), async () => { if (!await Windows.System.Launcher.LaunchUriAsync(new("mailto:takupoke@n624.jp"))) await Message(Tr("メールアプリを開けませんでした"), Tr("メールアプリから takupoke@n624.jp へお問い合わせください。")); }, "about-contact"),
            SettingsRow(Tr("配布ページを開く"), () => OpenBrowser(new("https://github.com/n624-dev/takupoke-win/releases"), Tr("配布ページ")), "about-releases")));
        Add(Button(Tr("配布URLをコピー"), () => { var data = new Windows.ApplicationModel.DataTransfer.DataPackage(); data.SetText("https://github.com/n624-dev/takupoke-win/releases"); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); return Task.CompletedTask; }));
    }
    private async Task ShowProductDocument(string title, string relative)
    {
        var path = Path.Combine(AppContext.BaseDirectory, relative);
        await Message(title, File.Exists(path) ? await File.ReadAllTextAsync(path) : Tr("この文書を読み込めませんでした。配布版を再インストールして、もう一度お試しください。"));
    }
    private Border MaterialCard(MaterialKind kind)
    {
        var snapshot = _model.Materials.GetValueOrDefault(kind); var source = snapshot?.Source;
        var state = snapshot?.AnalysisStatus(kind, ChangeNormalizer.EffectiveSchoolYear(_model.Preferences.DefaultSchoolYear, _model.Today)) ?? Tr("未選択");
        var summary = SettingsDescription(source is null ? state : source.OriginalName + "\n" + state);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(summary, "material-summary-" + kind);
        if (snapshot?.AcquisitionAttempt?.Failure is not null || snapshot?.ParseAttempt?.Failure is not null) summary.Foreground = WarningBrush;
        return Card(Panel(SettingsSectionTitle(AppViewModel.MaterialLabel(kind)), summary,
            MaterialButton(source is null ? Tr("資料を選択") : Tr("資料を選び直す"), () => SelectMaterial(kind), "select-material-" + kind),
            Button(Tr("詳細を見る"), () => OpenPage("material." + kind), "material-details-" + kind)));
    }
    private Task ShowAnalysis(MaterialKind kind) => OpenPage("analysis." + kind);
}
