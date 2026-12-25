using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Takupoke.Core;
using Takupoke.Win.ViewModels;
using Takupoke.Win.Platform;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private void BuildSettings()
    {
        TitleText(Tr("設定"), "page-settings");
        Add(SettingsGroup(SettingsRow(Tr("ステータス"), () => OpenPage("status"), "settings-status",
            _model.DataSummary.Title, _model.ServiceWarnings is { Count: > 0 } warnings ? Trf($"{string.Join(Tr("・"), warnings)}の稼働状況を確認してください。") : null)));
        Add(SettingsSectionTitle(Tr("データ")));
        Add(SettingsGroup(
            SettingsRow(Tr("時間割ファイル"), () => OpenPage("materials"), "settings-materials"),
            SettingsRow(Tr("学校行事"), () => OpenPage("events"), "settings-events"),
            SettingsRow(Tr("リンク・名称・授業時刻"), () => OpenPage("account"), "settings-account",
                _model.RevisionFailures.Count > 0 ? Tr("要確認") : _model.Revisions.Values.Any(value => value.Changed) ? Tr("更新あり") : null)));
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
        var opening = PreferenceControl(new ComboBox { MinWidth = 155, ItemsSource = new[] { Tr("既定のブラウザ"), Tr("アプリ内で開く") }, SelectedIndex = _model.Preferences.OpeningMode == LinkOpeningMode.External ? 0 : 1 });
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
            SettingsRow(Tr("個人予定"), () => { _personalError = null; return OpenPage("personal"); }, "settings-personal", PersonalSummary, icon: "person"),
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
    private Button SettingsRow(string label, Func<Task> action, string id, string? value = null, string? description = null, string? icon = null, Brush? tone = null)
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
            "settings-materials" => "folder", "settings-events" => "calendar", "settings-account" => "globe", "settings-class" => "people",
            "settings-notifications" => "bell", "settings-setup" => "settings", "settings-help" => "help", "settings-about" => "info",
            "about-contact" => "person", "about-releases" => "download", _ => "document"
        });
        symbol.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(symbol);
        var heading = Text(label, 15); heading.FontWeight = FontWeights.SemiBold;
        var content = Panel(heading); content.Spacing = 4;
        if (description is not null) content.Children.Add(SettingsDescription(description));
        if (value is not null)
        {
            var state = SettingsDescription(value); content.Children.Add(state);
            if (tone is not null) state.Foreground = symbol.Foreground = tone;
        }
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
    private double? _eventsYearDraft;
    private string? _eventsYearTextDraft;
    private void BuildMaterials()
    {
        TitleText(Tr("時間割ファイル"), "page-materials"); BackToSettings();
        var stop = Button(Tr("自動確認を中止"), () => { _model.SuspendAutomaticRefresh(); Render(); return Task.CompletedTask; }, "suspend-automatic-refresh");
        stop.IsEnabled = !_model.AutomaticRefreshPaused;
        var updates = Panel(SettingsSectionTitle(Tr("資料の更新確認")),
            OperationButton(Tr("選択したファイルの更新を確認"), _model.CheckFilesAsync, "refresh-materials"));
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
            if (year.Text.Trim().Length > 0 && (!int.TryParse(year.Text, out var value) || value is < 1900 or > 9998)) { await Message(Tr("年度を確認してください"), Tr("1900〜9998の学校年度を入力してください。")); return; }
            var selectedYear = year.Text.Trim();
            await SaveSchoolYearAsync(selectedYear);
        });
        Add(Card(Panel(SettingsSectionTitle(Tr("年のない変更日を補完")), SettingsDescription(Tr("空欄は現在の年度。1〜3月は翌年扱い。変更後は再解析してください。")), SettingInput(year), saveYear)));
    }
    private void BuildEventsSettings()
    {
        TitleText(Tr("学校行事"), "page-events"); BackToSettings();
        var eventsYear = OperationControl(new NumberBox { Header = Tr("学校年度"), Minimum = 1900, Maximum = 9998, Value = _eventsYearDraft ?? _model.Today.SchoolYear(), SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch });
        if (_eventsYearTextDraft is { } yearText) eventsYear.Text = yearText;
        eventsYear.RegisterPropertyChangedCallback(NumberBox.TextProperty, (_, _) => _eventsYearTextDraft = eventsYear.Text);
        AutomationProperties.SetAutomationId(eventsYear, "events-school-year");
        eventsYear.ValueChanged += (_, _) => _eventsYearDraft = eventsYear.Value;
        Add(Card(Panel(SettingsSectionTitle(Tr("行事データを取得")), SettingInput(eventsYear),
            OperationButton(Tr("選んだ年度の行事を取得"), () => _model.FetchEventsAsync(double.IsNaN(eventsYear.Value) ? _model.Today.SchoolYear() : (int)eventsYear.Value), "fetch-events"))));
        if (_model.EventsUpdateMessage is { } eventFailure) Add(Card(Text(eventFailure)));
        if (_model.EventsWarning is { } eventWarning) Add(Card(Text(eventWarning)));
        if (_model.EventStorageMessage is { } storageFailure) Add(Card(Text(storageFailure)));
        Add(SettingsSectionTitle(Tr("保存済みの年度")));
        if (_model.SavedEventYears.Count == 0) Add(Card(SettingsDescription(Tr("行事データをまだ取得していません。上で学校年度を選んで取得してください。"))));
        else
        {
            Add(SettingsGroup(_model.SavedEventYears.Select(savedYear => SettingsRow(Trf($"{savedYear}年度"), () => EventDetails(savedYear), "events-details-" + savedYear, Tr("取得済み"))).Cast<UIElement>().ToArray()));
            foreach (var savedYear in _model.SavedEventYears)
            {
                var state = _model.EventsSource(savedYear) is not { } source ? Tr("元PDFの更新状況は未確認です。") : source.Message
                    + (source is { LastSuccessfulMessage: { } previous, LastSuccessAt: { } at } && previous != source.Message ? Trf($"\n最終成功の結果：{previous}（{DisplayDateTime(at)}）") : "");
                if (!_model.ChecksEventsAutomatically(savedYear)) state += Tr("\nこの年度の自動確認は終了しました。必要なときは上の「選んだ年度の行事を取得」で更新できます。");
                var check = Panel(SettingsSectionTitle(Trf($"{savedYear}年度の元PDF確認")), SettingsDescription(state));
                if (_model.EventsSource(savedYear) is { } shown && (shown.UpdateWaiting || shown.ComparisonEnded)) check.Children.Add(EventsSourceLink(shown));
                Add(Card(check));
            }
        }
    }
    private void BuildNotificationSettings()
    {
        TitleText(Tr("通知・バックグラウンド"), "page-notifications"); BackToSettings();
        var changes = PreferenceControl(Switch(Tr("時間割変更"), _model.Preferences.NotifyChanges));
        BindPreferenceToggle(changes, current => current.NotifyChanges, (current, enabled) => current with { NotifyChanges = enabled, NotificationsSetupCompleted = true });
        var special = PreferenceControl(Switch(Tr("試験・返却"), _model.Preferences.NotifySpecials));
        BindPreferenceToggle(special, current => current.NotifySpecials, (current, enabled) => current with { NotifySpecials = enabled, NotificationsSetupCompleted = true });
        Add(Card(Panel(SettingsSectionTitle(Tr("通知する更新")), changes, special,
            SettingsDescription(Tr("時間割に表示していない変更は通知しません。「時間割変更を反映」がオフの間は、時間割変更の通知も届きません。")))));
        Add(Card(Panel(SettingsSectionTitle(Tr("通知の状態")), SettingsDescription(_model.NotificationStatus))));
        if (_model.PlatformPreferenceMessage is { } platformWarning) Add(Card(SettingsDescription(platformWarning)));
        Add(SettingsSectionTitle(Tr("バックグラウンド")));
        var tray = Switch(Tr("通知領域に常駐"), _model.Preferences.KeepInTray, _desktop is not null);
        BindPreferenceToggle(tray, current => current.KeepInTray, (current, enabled) => current with { KeepInTray = enabled },
            value => { _desktop?.SetTray(value.KeepInTray); return Task.CompletedTask; });
        var startup = Switch(Tr("Windowsへのサインイン時に起動"), _model.Preferences.AutoStart, !_model.OfflineTest);
        BindPreferenceToggle(startup, current => current.AutoStart, (current, enabled) => current with { AutoStart = enabled },
            value => DesktopIntegration.SetAutoStartAsync(value.AutoStart));
        Add(Card(Panel(tray, SettingsDescription(Tr("ウィンドウを閉じた後も更新を確認")), startup)));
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
            OperationButton(source is null ? Tr("資料を選択") : Tr("資料を選び直す"), () => SelectMaterial(kind), "select-material-" + kind),
            Button(Tr("詳細を見る"), () => OpenPage("material." + kind), "material-details-" + kind)));
    }
    private Task ShowAnalysis(MaterialKind kind) => OpenPage("analysis." + kind);
}
