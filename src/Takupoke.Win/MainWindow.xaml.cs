using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Win.ViewModels;
using Takupoke.Win.Platform;
using Microsoft.Windows.Storage.Pickers;

namespace Takupoke.Win;

public sealed partial class MainWindow : Window
{
    private readonly AppViewModel _model;
    // A visit ends even when the user later returns to the same page and item.
    private long _pageVersion;
    private string _page { get; set { if (field != value) _pageVersion++; field = value; } } = "home";
    private string? _renderedPage;
    private object? _dialogOwner;
    private bool _dialogOpen => _dialogOwner != null;
    private ContentDialog? _activeDialog;
    private bool _ready;
    private bool _foregroundRequested;
    private bool _selectingMaterial;
    private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibility = new();
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _themeTimer;
    private bool _lastHighContrast;
    private DesktopIntegration? _desktop;
    private InstallerCloseRequest? _installerClose;
    private bool _exitRequested;
    private bool _initialSetupOffered;
    private bool _windowActive;
    private int _offlineClockTicks;
    private readonly List<Control> _operationControls = [];
    private readonly List<Control> _preferenceControls = [];
    public MainWindow()
    {
        InitializeComponent();
        ConfigureWindowChrome();
        _model = new(DispatcherQueue);
        ApplyLanguage();
        // HighContrastChanged subscription fails for some unpackaged installations.
        // Poll only the display setting; native ThemeResources still follow Windows.
        _lastHighContrast = _accessibility.HighContrast;
        KeepPageScroll();
        if (_model.OfflineTest) ObserveWeekInput();
        PageColumns.SizeChanged += (_, _) => ResizeWeekPane();
        _themeTimer = DispatcherQueue.CreateTimer(); _themeTimer.Interval = TimeSpan.FromSeconds(15);
        _themeTimer.Tick += (_, _) => { var current = _accessibility.HighContrast; if (current != _lastHighContrast) { _lastHighContrast = current; ApplyWindowChrome(); if (_ready) RebuildForm(); } };
        _themeTimer.Start();
        RootGrid.ActualThemeChanged += (_, _) => { ApplyWindowChrome(); if (_ready) RebuildForm(); };
        _uiSettings.TextScaleFactorChanged += (_, _) => DispatcherQueue.TryEnqueue(() => { if (_ready) RebuildForm(); });
        _model.SnapshotChanged += () => { if (_shownLanguage != Localization.Language) { ApplyLanguage(); _formPage = null; _desktop?.RefreshTrayName(); } Render(); OfferInitialSetup(); };
        _model.StatusChanged += StatusChanged;
        _model.PersonalStatusChanged += PersonalStatusChanged;
        _model.ClockChanged += () =>
        {
            if (_model.OfflineTest)
                try { File.WriteAllText(Path.Combine(_model.Root, "offline-clock-ticks.txt"), (++_offlineClockTicks).ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch { }
            if (_page == "timetable" && !_selectingMaterial) Render();
        };
        _model.HomeClockChanged += () => { if (_page == "home" && !_selectingMaterial) Render(); };
        _model.PropertyChanged += (_, _) => UpdateStatus();
        _model.PrivateDataCleared += () => { _selectedDetail = _reboundDetail = null; WeekPane.Content = null; ClosePrivatePopups(); if (_activeDialog is { } active) { active.Content = null; active.Hide(); } CloseBrowser(); ClearPdfPage(); _pdfDialog?.Hide(); Render(); };
        _model.CountdownActivated += OpenCountdownNotice;
        _model.NotificationActivated += () =>
        {
            _selectedDetail = null;
            _weekDialog?.Hide();
            if (ReferenceEquals(Navigation.SelectedItem, Navigation.MenuItems[2])) { _page = "timetable"; Render(); }
            else Navigation.SelectedItem = Navigation.MenuItems[2];
            ShowWindow();
        };
        var display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
        if (display is not null)
        {
            var work = display.WorkArea; var width = Math.Min(1150, work.Width); var height = Math.Min(820, work.Height);
            AppWindow.MoveAndResize(new(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        }
        else AppWindow.Resize(new(1150, 820));
        Navigation.SelectedItem = Navigation.MenuItems[0];
        RootGrid.Loaded += Loaded;
        Activated += (_, args) =>
        {
            var active = args.WindowActivationState != WindowActivationState.Deactivated;
            var returned = active && !_windowActive; _windowActive = active;
            _model.SetEventSourceChecksActive(active);
            UpdateStatusVisibility();
            if (returned && _ready) _ = _model.ResumeAutomaticRefreshAsync(refresh: !_selectingMaterial);
        };
        AppWindow.Closing += (_, args) =>
        { if (!_exitRequested && _model.Preferences.KeepInTray && _desktop?.TrayAvailable == true) { args.Cancel = true; AppWindow.Hide(); } };
        Closed += async (_, _) => { _pageSearch = null; _windowActive = false; UpdateStatusVisibility(); _themeTimer?.Stop(); CloseBrowser(); _installerClose?.Dispose(); _desktop?.Dispose(); Program.OpenRequested = null; await _model.DisposeAsync(); };
        Program.OpenRequested = () => DispatcherQueue.TryEnqueue(ShowWindow);
        // Without this the installer still ends the app, only later and by force.
        try { _installerClose = new(WinRT.Interop.WindowNative.GetWindowHandle(this), () => DispatcherQueue.TryEnqueue(() => { _exitRequested = true; Close(); })); }
        catch (System.ComponentModel.Win32Exception) { }
    }
    private AppLanguage? _shownLanguage;
    /// <summary>The texts outside the pages, which are not rebuilt with them.</summary>
    private void ApplyLanguage()
    {
        _shownLanguage = Localization.Language;
        Title = Tr("たくポケ");
        string[] pages = [Tr("ホーム"), Tr("学習"), Tr("時間割"), Tr("設定")];
        for (var index = 0; index < pages.Length; index++) ((NavigationViewItem)Navigation.MenuItems[index]).Content = pages[index];
        CancelButton.Content = Tr("処理を中止"); DismissStatusButton.Content = Tr("閉じる");
        AutomationProperties.SetName(DismissStatusButton, Tr("結果を閉じる"));
    }
    private async void Loaded(object sender, RoutedEventArgs args)
    {
        if (_ready) return;
        _ready = true;
        if (!_model.OfflineTest)
        {
            try
            {
                _desktop = new(WinRT.Interop.WindowNative.GetWindowHandle(this));
                _desktop.LockedChanged += locked => _ = _model.SetLockedAsync(locked);
                if (!DesktopIntegration.IsInputDesktopAccessible()) await _model.SetLockedAsync(true);
                _desktop.Resumed += () => _ = _model.ResumeAfterSystemPauseAsync(); _desktop.Suspended += _model.Cancel;
                _desktop.OpenRequested += ShowWindow; _desktop.ExitRequested += () => { _exitRequested = true; Close(); };
            }
            catch { await _model.SetLockedAsync(true); await Message(Tr("Windowsとの連携を開始できません"), Tr("ロック通知を受け取れないため学校データの利用を停止しました。通常ユーザー権限で再起動してください。")); }
        }
        await _model.InitializeLocalAsync();
        if (_desktop is not null)
        {
            try { _desktop.SetTray(_model.Preferences.KeepInTray); }
            catch { await Message(Tr("通知領域に表示できません"), Tr("ウィンドウを閉じると完全終了します。Windowsの通知領域を確認してください。")); }
            if (_model.Preferences.AutoStart)
            {
                try { await DesktopIntegration.SetAutoStartAsync(true); }
                catch { await Message(Tr("自動起動を設定できません"), Tr("Windowsへのサインイン時に起動する設定を反映できませんでした。設定の「通知・バックグラウンド」で設定し直してください。")); }
            }
            if (_desktop.TrayAvailable && Program.StartInBackground && _model.Preferences.SetupCompleted && _model.Preferences.SetupIndex() < 0 && !_foregroundRequested) AppWindow.Hide();
        }
        await _model.RefreshAfterInitializationAsync();
        OfferInitialSetup();
    }
    private void OfferInitialSetup()
    {
        if (!_ready || _initialSetupOffered || _model.Locked || _model.Busy || !_model.PreferencesReady) return;
        if (_model.PeriodChangedNotice || _model.RetentionReadFailed || _model.RetentionRecoveryNeeded) return;
        if (_model.Preferences.SetupIndex() >= 0) { _ = InitialSetup(); return; }
        if (_model.OfflineTest || _model.Preferences.SetupCompleted) return;
        if (_model.TimesRecord is not null || _model.Materials.Values.Any(item => item.Source is not null))
        {
            _initialSetupOffered = true;
            _ = _model.SavePreferencesAsync(p => p with { SetupCompleted = true });
        }
        else _ = InitialSetup();
    }
    private void ShowWindow() { _foregroundRequested = true; AppWindow.Show(); Activate(); }
    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item) _page = (string)item.Tag;
        if (_model is not null)
        {
            Render(); CheckLearningData();
        }
    }
    private void Navigation_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem { Tag: string page } || _page == page) return;
        _page = page; Render(); CheckLearningData();
    }
    private void CheckLearningData() { if (_ready && _page == "learning") _ = _model.CheckLinkRevisionAsync(includeSyllabus: true); }
    private void Cancel_Click(object sender, RoutedEventArgs args) => _model.Cancel();
    private void DismissStatus_Click(object sender, RoutedEventArgs args) => _model.DismissStatus();
    private TextBlock? _inlineStatus;
    private bool _statusInView;
    private string? _announcedWarning;

    private TextBlock SharedWarning(string message) => InlineStatus(ScheduleWarning(message));

    private TextBlock InlineStatus(TextBlock text)
    {
        _inlineStatus = text;
        _statusInView = false;
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        text.Loaded += (_, _) => { if (ReferenceEquals(text, _inlineStatus)) UpdateStatus(); };
        text.EffectiveViewportChanged += (_, args) =>
        {
            if (!ReferenceEquals(text, _inlineStatus)) return;
            var viewport = args.EffectiveViewport;
            _statusInView = viewport.Y <= 0 && viewport.Y + viewport.Height >= text.ActualHeight
                && text.ActualHeight > 0 && viewport.Width > 0;
            UpdateStatus();
        };
        return text;
    }

    private void UpdateStatus()
    {
        var status = _model.Status;
        if (_model.Busy || status != _announcedWarning) _announcedWarning = null;
        var inline = !_model.Busy && !_dialogOpen && _statusInView && _inlineStatus is { IsLoaded: true } text
            && AutomationProperties.GetName(text) == status;
        var showResult = !inline && status.Length > 0;
        StatusBar.Visibility = _model.Busy || showResult ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = _model.Busy ? _model.OperationStatus : showResult ? status : "";
        DismissStatusButton.Visibility = !_model.Busy && showResult ? Visibility.Visible : Visibility.Collapsed;
        var source = inline ? _inlineStatus : StatusText;
        if (!_model.Busy && status.Length > 0 && status == _model.SharedUpdateMessage
            && _announcedWarning is null && source is { IsLoaded: true }
            && FrameworkElementAutomationPeer.CreatePeerForElement(source) is { } peer)
        {
            _announcedWarning = status;
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        Activity.Visibility = CancelButton.Visibility = _model.Busy ? Visibility.Visible : Visibility.Collapsed;
        PageHost.IsEnabled = WeekPane.IsEnabled = !_model.Locked;
        foreach (var control in _operationControls)
            control.IsEnabled = !_model.Busy && _model.PreferencesReady && !_model.Locked;
        foreach (var control in _preferenceControls) control.IsEnabled = _model.PreferencesReady && !_model.Locked;
    }
    private (bool, bool, bool, bool) _renderedRecovery;
    private int _renderedSetupIndex = -1;
    private void Render()
    {
        if (_dialogOpen || DeferRenderForPopups()) { UpdateStatus(); return; }
        _popupRenderPending = false;
        LeaveClearedSubject();
        var recoveryState = (_model.PeriodChangedNotice, _model.RetentionReadFailed, _model.RetentionRecoveryNeeded, _model.Locked);
        if (_renderedRecovery != recoveryState) { _formPage = null; _renderedRecovery = recoveryState; }
        var setupIndex = _page == "setup" ? _model.Preferences.SetupIndex() : -1;
        var stepChanged = _renderedSetupIndex != setupIndex;
        _renderedSetupIndex = setupIndex;
        if (stepChanged) _formPage = null;
        if (RefreshForm()) return;
        var pageChanged = _renderedPage != _page || stepChanged;
        if (!pageChanged && _page == "timetable" && !_restoringTimetableScroll && _timetableScroller is { } previousScroller)
            _timetableScrollPosition = (_timetableScrollKey, previousScroller.HorizontalOffset, _pageScrollTarget ?? PageScroller.VerticalOffset);
        else if (pageChanged) _timetableScrollPosition = null;
        _timetableScroller = null; _renderedPage = _page;
        var focusId = stepChanged ? "" : FocusedId();
        var arrival = _arrival?.Page == _page ? _arrival : null; _arrival = null;
        // Keep body text on theme brushes; tint only standard controls and explicit actions.
        RootGrid.Resources.ThemeDictionaries.Clear();
        if (_model.Preferences.MainColor != "default")
            foreach (var theme in new[] { "Light", "Dark" })
            {
                var dark = theme == "Dark"; var tint = MainAccentColor(dark); var tintText = TextOnTint(tint);
                var resources = new ResourceDictionary();
                resources["AccentFillColorDefaultBrush"] = new SolidColorBrush(tint);
                resources["AccentFillColorSecondaryBrush"] = new SolidColorBrush(tint) { Opacity = ReadableFillOpacity(tint, tintText, dark, 0.9) };
                resources["AccentFillColorTertiaryBrush"] = new SolidColorBrush(tint) { Opacity = ReadableFillOpacity(tint, tintText, dark, 0.8) };
                resources["AccentTextFillColorPrimaryBrush"] = new SolidColorBrush(ReadableTextColor(tint, dark));
                resources["TextOnAccentFillColorPrimaryBrush"] = new SolidColorBrush(tintText);
                RootGrid.Resources.ThemeDictionaries[theme] = resources;
            }
        // Explicitly retain the standard WinUI high-contrast palette even with a selected tint.
        if (_model.Preferences.MainColor != "default")
        {
            var highContrast = new ResourceDictionary();
            foreach (var key in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", "AccentTextFillColorPrimaryBrush", "TextOnAccentFillColorPrimaryBrush" })
                highContrast[key] = Application.Current.Resources[key];
            RootGrid.Resources.ThemeDictionaries["HighContrast"] = highContrast;
        }
        foreach (var theme in new[] { "Light", "Dark" })
            ((SolidColorBrush)((ResourceDictionary)Navigation.Resources.ThemeDictionaries[theme])["NavigationViewSelectionIndicatorForeground"]).Color = MainAccentColor(theme == "Dark");
        _inlineStatus = null; _statusInView = false;
        ResetWeekPane(pageChanged);
        _pageSearch = null;
        PageContent.Children.Clear(); _operationControls.Clear(); _preferenceControls.Clear();
        UpdatePageLayout();
        PageContent.Spacing = 24;
        if (_page.StartsWith("material.", StringComparison.Ordinal) && Enum.TryParse<MaterialKind>(_page[9..], out var material)) BuildMaterialDetails(material);
        else if (_page.StartsWith("analysis.", StringComparison.Ordinal) && Enum.TryParse<MaterialKind>(_page[9..], out var analysed)) BuildAnalysis(analysed);
        else if (_page.StartsWith(PdfRecoveryPage, StringComparison.Ordinal) && Enum.TryParse<MaterialKind>(_page[PdfRecoveryPage.Length..], out var refused)) BuildPdfRecovery(refused);
        else if (_page == "account") BuildAccountData();
        else if (_page == "setup") BuildSetup();
        else if (_page == "help") BuildHelp();
        else if (_page == "licenses") BuildLicenses();
        else if (_page == "materials") BuildMaterials();
        else if (_page == "events") BuildEventsSettings();
        else if (_page == "status") BuildPublicStatus();
        else if (_page == "status.events") BuildEventsStatus();
        else if (_page == "status.diagnostics") BuildDiagnostics();
        else if (_page.StartsWith(ServicePage, StringComparison.Ordinal) && Enum.TryParse<PublicService>(_page[ServicePage.Length..], out var service)) BuildServiceStatus(service);
        else if (_page == "notifications") BuildNotificationSettings();
        else if (_page == "about") BuildAbout();
        else if (_page == "personal") BuildPersonalEvents();
        else if (_page == "personal.add") BuildPersonalAdd();
        else if (_page == "personal.item") BuildPersonalItem();
        else if (_page == "syllabus") BuildSyllabus();
        else if (_page == SubjectPage && _syllabusEntry is { } entry) BuildSubject(entry);
        else if (_page == "syllabus.plan" && _syllabusEntry is { } planned) BuildPlan(planned.Subject);
        else if (_page == "syllabus.evaluation" && _syllabusEntry is { } evaluated) BuildEvaluation(evaluated.Subject);
        else if (_page == "syllabus.method" && _syllabusEntry is { } taught) BuildMethod(taught.Subject);
        else if (_page == "countdown") BuildCountdownList();
        else if (_page == "countdown.item") BuildCountdownItem();
        else if (_page == "countdown.pick") BuildCountdownPicker();
        else if (_page == "countdown.edit") BuildCountdownEditor();
        else switch (_page) { case "learning": BuildLearning(); break; case "links": BuildLinks(); break; case "timetable": BuildTimetable(); break; case "settings": BuildSettings(); break; default: BuildHome(); break; }
        if (_model.PeriodChangedNotice && !_model.Locked)
        {
            PageContent.Children.Insert(0, Card(Panel(SettingsSectionTitle(Tr("保存データを削除しました")),
                Text(Tr("保存期間が切り替わりました。ファイルを選び直し、学校アカウントで授業時刻を再取得してください。")),
                PreferenceControl(Button(Tr("設定する"), () => { _model.DismissPeriodNotice(); return InitialSetup(); }, "period-setup")),
                Button(Tr("あとで"), () => { _model.DismissPeriodNotice(); Render(); return Task.CompletedTask; }, "period-later"))));
        }
        if (_model.RetentionReadFailed || _model.RetentionRecoveryNeeded)
        {
            var recovery = Panel(ScheduleWarning(_model.RetentionRecoveryNeeded ? Tr("保存期間の管理情報が破損しているため、学校データを利用できません。") : Tr("保存期間の管理情報を読み込めません。")),
                Button(Tr("再試行"), _model.RetryScheduleReadAsync, "retention-retry"),
                Button(Tr("公開の学校行事"), () => OpenPage("events"), "retention-events"),
                Button(Tr("カウントダウン"), () => OpenPage("countdown"), "retention-countdown"));
            if (_model.RetentionRecoveryNeeded) recovery.Children.Add(Button(Tr("保存期間の管理情報を復旧"), async () =>
            {
                if (await Dialog(Tr("学校データを初期化して復旧しますか？"),
                    Text(Tr("破損した管理情報を隔離し、保存済みの学校データを削除して保存期間を設定し直します。個人設定・公開行事・OneDriveなどの元ファイルは保持します。")),
                    Tr("初期化して復旧"), Tr("キャンセル")) == ContentDialogResult.Primary)
                    await _model.RecoverRetentionAsync();
            }, "recover-retention"));
            PageContent.Children.Insert(0, Card(recovery));
        }
        AddStorageRecovery();
        UpdateStatus();
        if (pageChanged)
        {
            var page = _page; var offset = arrival?.Offset ?? 0;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_page != page) return;
                if (offset > 0) PageScroller.UpdateLayout();
                PageScroller.ChangeView(0, offset, null, true);
            });
        }
        // The timetable keeps its own scroll position, and its side pane asks for the focus.
        var quiet = !pageChanged && _page != "timetable";
        if (_weekFocus is { } requestedFocus) { focusId = requestedFocus; _weekFocus = null; }
        if (arrival is not null) focusId = arrival.Focus;
        if (focusId.Length > 0) QueueFocus(focusId, quiet, arrival?.Open == true);
        UpdateStatusVisibility();
    }
    private Windows.UI.Color MainAccentColor(bool? dark = null) => _model.Preferences.MainColor == "default"
        ? _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent) : LinkColor(_model.Preferences.MainColor, dark);
    private Brush ActionBrush => _accessibility.HighContrast
        ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : new SolidColorBrush(ReadableTextColor(MainAccentColor(), RootGrid.ActualTheme == ElementTheme.Dark));
    private Brush WarningBrush => _accessibility.HighContrast
        ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : new SolidColorBrush(ReadableTextColor(Windows.UI.Color.FromArgb(255, 0xEA, 0x58, 0x0C), RootGrid.ActualTheme == ElementTheme.Dark));
    private Button AccentButton(string label, Func<Task> action, string? id = null)
    { var button = Button(label, action, id); button.Foreground = ActionBrush; return button; }
    private static Control? FindById(DependencyObject root, string id)
    {
        if (root is Control control && AutomationProperties.GetAutomationId(control) == id) return control;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindById(VisualTreeHelper.GetChild(root, index), id) is { } result) return result;
        return null;
    }
    private static string DisplayDateTime(DateTimeOffset value) => DateText.DateTime(value);
    private static TextBlock Text(string value, double size = 14) => new() { Text = value, FontSize = size, LineHeight = size * 1.5, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private static StackPanel Panel(params UIElement[] elements)
    { var panel = new StackPanel { Spacing = 12 }; foreach (var element in elements) panel.Children.Add(element); return panel; }
    private Button Button(string label, Func<Task> action, string? id = null)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 10, 16, 10), MinHeight = 40, CornerRadius = new CornerRadius(8) };
        AutomationProperties.SetAutomationId(button, id ?? label);
        AutomationProperties.SetName(button, label);
        button.Click += async (_, _) => { try { await action(); } catch { if (!_dialogOpen) await Message(Tr("処理を完了できませんでした"), Tr("操作を完了できませんでした。選択した資料や設定を確認し、もう一度お試しください。保存済みの資料は引き続き表示します。")); } };
        return button;
    }
    private void Add(UIElement element) { RegisterPopupTree(element); PageContent.Children.Add(element); }
    private T OperationControl<T>(T control) where T : Control { _operationControls.Add(control); control.IsEnabled = !_model.Busy && _model.PreferencesReady; return control; }
    private T PreferenceControl<T>(T control) where T : Control { _preferenceControls.Add(control); control.IsEnabled = _model.PreferencesReady; return control; }
    private Button WrappingButton(string label, Func<Task> action, string id)
    {
        var button = Button(label, action, id);
        var caption = Text(label); caption.IsTextSelectionEnabled = false;
        button.Content = caption;
        return button;
    }
    private Button MaterialButton(string label, Func<Task> action, string id)
    {
        var button = WrappingButton(label, action, id);
        button.IsEnabled = _model.PreferencesReady && !_model.Locked;
        return button;
    }
    private Button OperationButton(string label, Func<Task> action, string? id = null) => OperationControl(Button(label, action, id));
    private void TitleText(string title, string id) { var heading = Text(title, 30); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; AutomationProperties.SetAutomationId(heading, id); Add(heading); }
    private static Border Card(UIElement content) => new() { Child = content, Padding = new Thickness(20), CornerRadius = new CornerRadius(12),
        Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"] };
    private async Task<ContentDialogResult> Dialog(string title, UIElement content, string? primary = null,
        string? secondary = null, Action<ContentDialog>? configure = null)
    {
        if (_dialogOpen) return ContentDialogResult.None;
        var owner = new object(); _dialogOwner = owner;
        ContentDialog? dialog = null;
        try
        {
            RegisterPopupTree(content);
            var scroll = new ScrollViewer { Content = new Border { Child = content, Padding = new Thickness(0, 4, 12, 8) },
                MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = title,
                Content = scroll,
                PrimaryButtonText = primary ?? Tr("閉じる"), CloseButtonText = secondary ?? "", DefaultButton = ContentDialogButton.Primary };
            _activeDialog = dialog;
            configure?.Invoke(dialog);
            return await dialog.ShowAsync();
        }
        finally
        {
            if (ReferenceEquals(_activeDialog, dialog)) _activeDialog = null;
            if (ReferenceEquals(_dialogOwner, owner)) _dialogOwner = null;
            Render();
        }
    }
    private Task Message(string title, string message) => Dialog(title, Text(message));
    private async Task SelectMaterial(MaterialKind kind)
    {
        var context = _model.SelectionContext;
        _selectingMaterial = true;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = Trf($"{AppViewModel.MaterialLabel(kind)}を選択"), SettingsIdentifier = "takupoke-" + kind };
            picker.FileTypeFilter.Add(kind == MaterialKind.Changes ? ".xlsx" : ".pdf");
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                if (string.IsNullOrWhiteSpace(file.Path))
                    await Message(Tr("原本の場所を確認できません"), Tr("OneDriveの同期フォルダーにあるPDF・XLSXを選択してください。選択情報は変更していません。"));
                else { _selectingMaterial = false; await _model.SelectAsync(kind, file.Path, context); }
            }
        }
        finally { _selectingMaterial = false; Render(); }
    }
    private async Task InitialSetup()
    {
        _initialSetupOffered = true;
        var visit = _pageVersion;
        if (_model.Preferences.SetupIndex() < 0 && !await _model.SavePreferencesWithResultAsync(p => p.AtSetupStep(0))) return;
        if (visit == _pageVersion && !_model.Locked) await OpenPage("setup");
    }
}
