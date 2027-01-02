using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Automation;
using Microsoft.Win32;
using Takupoke.Core;
using Takupoke.Infrastructure.Storage;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Parsing;
using System.Text;
using Takupoke.Infrastructure.Materials;
using Takupoke.Win.Platform;

namespace Takupoke.Win.UITests;

internal static partial class Program
{
    private static bool TableFitsContentHeight()
    {
        var probe = WaitElement("timetable-grid-scroller").Current.Name;
        double Value(string key)
        {
            var match = System.Text.RegularExpressions.Regex.Match(probe, @"; " + key + @"=([^;]+);");
            return match.Success ? double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
        }
        return Value("contentHeight") > 0 && Math.Abs(Value("tableHeight") - Value("contentHeight")) <= 2;
    }

    /// <summary>Moves the controls and the notices above the week out of the way, by the distance measured on the page.</summary>
    private static void RevealTimetable()
    {
        ScrollPattern Page() => (ScrollPattern)WaitElement("page-scroller").GetCurrentPattern(ScrollPattern.Pattern);
        if (Page().Current.VerticallyScrollable)
        {
            Page().SetScrollPercent(ScrollPattern.NoScroll, 0);
            Wait(() => Page().Current.VerticalScrollPercent < 0.5 && Visible("timetable-display-options"), "The timetable page starts at its top");
            var viewport = VisiblePageBounds(); var extent = viewport.Height * (100 / Page().Current.VerticalViewSize - 1);
            var distance = WaitElement("timetable-display-options").Current.BoundingRectangle.Top - viewport.Top;
            Page().SetScrollPercent(ScrollPattern.NoScroll, Math.Clamp(distance / extent * 100, 0, 100));
        }
        Wait(() => Visible("timetable-clock-label-1"), "The first period of the week is on the page");
    }

    private static void CheckTimetableColumns()
    {
        var table = WaitElement("timetable-grid-scroller");
        var scroll = (ScrollPattern)table.GetCurrentPattern(ScrollPattern.Pattern);
        if (scroll.Current.HorizontallyScrollable)
            scroll.SetScrollPercent(100, ScrollPattern.NoScroll);
        var last = Identified("timetable-day-").OrderBy(element => element.Current.AutomationId).Last();
        Wait(() => Math.Abs(last.Current.BoundingRectangle.Right - table.Current.BoundingRectangle.Right) < 20,
            "The last weekday reaches the right edge of the timetable");
        var header = last.Current.BoundingRectangle;
        Require(header.Width >= table.Current.BoundingRectangle.Width / 10, "The last weekday has a full column");
        // Check the rendered heading as well as its automation peer. Avoid the rounded border.
        var width = (int)(header.Width * .8); var height = (int)header.Height - 8;
        Require(width > 0 && height > 0 && VisiblePageBounds().Contains(header), "The last heading is visible");
        Thread.Sleep(250);
        using var image = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(image))
            graphics.CopyFromScreen((int)(header.Left + header.Width * .1), (int)header.Top + 4, 0, 0, image.Size);
        var background = image.GetPixel(0, 0);
        var ink = 0;
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image.GetPixel(x, y);
                if (Math.Abs(pixel.R - background.R) + Math.Abs(pixel.G - background.G) + Math.Abs(pixel.B - background.B) > 120) ink++;
            }
        Require(ink > 20, "The screenshot contains text in the last weekday heading");
        if (scroll.Current.HorizontallyScrollable)
        {
            scroll.SetScrollPercent(0, ScrollPattern.NoScroll);
            Wait(() => scroll.Current.HorizontalScrollPercent < .5, "The first period column is back in view");
        }
    }

    private static void CheckLinkGlyph()
    {
        var bounds = WaitElement("link-fake-study").Current.BoundingRectangle;
        // The tile starts after 12 logical pixels of padding and measures 40 square.
        var scale = bounds.Height / 64;
        var centerX = bounds.Left + 32 * scale;
        var centerY = bounds.Top + bounds.Height / 2;
        var half = (int)Math.Round(11 * scale);
        Require(half > 0 && _window!.Current.BoundingRectangle.Contains(bounds), "The fictional link tile is on screen");
        using var image = new Bitmap(2 * half, 2 * half);
        using (var graphics = Graphics.FromImage(image))
            graphics.CopyFromScreen((int)centerX - half, (int)centerY - half, 0, 0, image.Size);
        var white = 0;
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y) is { R: > 200, G: > 200, B: > 200 }) white++;
        Require(white >= 5, "The blue link tile contains a white glyph");
    }

    private static void CheckLinkColumns(string theme)
    {
        var original = _window!.Current.BoundingRectangle;
        void Resize(int width) => Require(SetWindowPos(_process!.MainWindowHandle, 0, (int)original.Left, (int)original.Top,
            width, (int)original.Height, 0x0044), "Resize the link list");
        foreach (var wide in new[] { true, false })
        {
            Resize(wide ? 1000 : 580);
            foreach (var search in new[] { false, true })
            {
                SetSearch(search ? "リンク" : "");
                Wait(() =>
                {
                    if (Shows("検索結果") != search || Find("link-fake-study") is not { } study || Find("link-fake-second") is not { } other) return false;
                    var a = other.Current.BoundingRectangle; var b = study.Current.BoundingRectangle;
                    return !a.IsEmpty && !b.IsEmpty && (wide ? a.Top == b.Top && a.Right < b.Left : a.Bottom < b.Top && a.Left == b.Left);
                }, "Links follow reading order at both widths");
                RequireOrder("Links", "link-fake-second", "link-menu-fake-second", "link-fake-study", "link-menu-fake-study");
                WaitElement("link-fake-second").SetFocus();
                foreach (var id in new[] { "link-menu-fake-second", "link-fake-study", "link-menu-fake-study" })
                {
                    System.Windows.Forms.SendKeys.SendWait("{TAB}");
                    Wait(() => Find(id)?.Current.HasKeyboardFocus == true, "Tab moves to " + id);
                }
                Capture(theme + (wide ? "-wide" : "-narrow") + (search ? "-link-search" : "-link-categories"));
            }
        }
        SetSearch(""); Resize((int)original.Width);
        Wait(() => !Shows("検索結果"), "Clearing the search restores categories");
    }

    private static bool AdjacentButtons(string first, string second)
    {
        if (Find(first) is not { } left || Find(second) is not { } right) return false;
        var a = left.Current.BoundingRectangle; var b = right.Current.BoundingRectangle;
        return !a.IsEmpty && !b.IsEmpty && a.Right < b.Left && Math.Abs(a.Top - b.Top) < 2
            && b.Left - a.Right <= Math.Min(a.Height, b.Height) / 2;
    }

    private static void CheckWeekPane(string theme, DateOnly monday)
    {
        var original = _window!.Current.BoundingRectangle;
        void Resize(int width)
        {
            Require(SetWindowPos(_process!.MainWindowHandle, 0, (int)original.Left, (int)original.Top, width, (int)original.Height, 0x0044),
                "Resize the synthetic timetable window");
            Wait(() => Math.Abs(_window!.Current.BoundingRectangle.Width - width) < 3, "The window is arranged");
        }
        const int wide = 1500;
        Resize(wide);
        Wait(() => Find("timetable-change-list") is { } list && list.Current.BoundingRectangle.Left >= VisiblePageBounds().Right - 1,
            "The changes are beside the grid");
        Require(WaitElement("timetable-week-range").Current.Name == DateText.Numeric(monday) + "〜" + DateText.Numeric(monday.AddDays(6)),
            "The range covers the whole week");
        Require(WaitElement("timetable-change-classes").Current.Name.Contains("3-IT"), "The list shows its inherited class");
        Invoke("timetable-change-classes");
        Wait(() => IsChecked("class-3_IT") && Shows("1クラス選択中（上限30クラス）"), "The inherited class starts checked");
        Toggle("class-1_1");
        Wait(() => Shows("2クラス選択中（上限30クラス）"), "The class count updates before applying");
        Wait(() => AdjacentButtons("class-group-select-1年 ホームルーム", "class-group-clear-1年 ホームルーム"), "Group actions sit next to each other");
        Capture(theme + "-change-class-picker"); Invoke(ByName("キャンセル"));
        Wait(() => Find("class-selection-count") is null, "Cancel returns to the changes");
        RevealTimetable();
        Wait(() =>
        {
            if (Find("timetable-change-list") is not { } list || !TryMeasuredPageBounds(out var page)) return false;
            var bounds = list.Current.BoundingRectangle;
            return !bounds.IsEmpty && bounds.Left >= page.Right - 1
                && bounds.Top >= page.Top - 1 && bounds.Top <= page.Top + page.Height / 10;
        }, "The changes start at the top of the right pane");
        Capture(theme + "-week-pane-changes");
        var lesson = Read(() => FindLessons("架空科目甲").FirstOrDefault()?.Current.AutomationId, "a regular lesson");
        Invoke(lesson);
        Wait(() => Find("timetable-side-pane-close")?.Current.HasKeyboardFocus == true && Shows("通常の授業")
            && Find(lesson)?.Current.Name.Contains("選択中") == true, "The pane identifies the selected lesson and takes keyboard focus");
        Wait(() => !((ScrollPattern)WaitElement("timetable-grid-scroller").GetCurrentPattern(ScrollPattern.Pattern)).Current.HorizontallyScrollable,
            "The week fits beside the selected lesson");
        CheckTimetableColumns();
        Capture(theme + "-week-pane-lesson");
        const string layerId = "timetable-layer-changes";
        ProbeWeekPointer("before resize", layerId);
        Resize(1000);
        Wait(() => Find("timetable-side-pane-close") is null && Shows("授業詳細") && Shows("架空科目甲（正式名称）"),
            "A 1000 pixel window keeps the lesson in a dialog");
        Capture(theme + "-week-dialog-1000");
        Resize(680);
        Wait(() => Find("timetable-side-pane-close") is null && Shows("授業詳細") && Shows("架空科目甲（正式名称）"),
            "Narrowing the window transfers the selected lesson to a dialog");
        Capture(theme + "-week-dialog-lesson");
        Resize(wide);
        Wait(() => Find("timetable-side-pane-close") is not null && Shows("架空科目甲（正式名称）"), "Widening restores the detail pane");
        Invoke("timetable-side-pane-close");
        Wait(() => Find(lesson)?.Current.HasKeyboardFocus == true && Find("timetable-change-list") is not null, "Close restores focus and the list");
        Invoke("timetable-change-0");
        Wait(() => Find("timetable-side-pane-close") is not null && Shows("変更内容"), "A change opens in the pane");
        Capture(theme + "-week-pane-change-detail");
        ProbeWeekPointer("before close", layerId);
        Invoke("timetable-side-pane-close");
        WaitElement("timetable-change-list");
        ProbeWeekPointer("after close", layerId);
        RevealTimetable();
        // The display menu and the first period can be visible before the layer button settles.
        var center = Point.Empty;
        var entered = false;
        var loggedMiss = false;
        var lastBounds = System.Windows.Rect.Empty;
        double lastScroll = double.NaN;
        var stableSamples = 0;
        var observation = "";
        bool PointAtLayer()
        {
            observation = "waiting for layer";
            if (Find(layerId) is not { } button) return false;
            observation = $"bounds={button.Current.BoundingRectangle};waiting for page scroll pattern";
            if (Find("page-scroller") is not { } page || !page.TryGetCurrentPattern(ScrollPattern.Pattern, out var pattern)) return false;
            var scroller = (ScrollPattern)pattern;
            var state = scroller.Current;
            var scroll = state.VerticalScrollPercent;
            var bounds = button.Current.BoundingRectangle;
            observation = $"bounds={bounds};scroll={scroll};waiting for measured viewport";
            if (!TryMeasuredPageBounds(out var viewport)) return false;
            var enabled = button.Current.IsEnabled;
            var on = button.Current.Name.Contains("オン");
            observation = $"bounds={bounds};viewport={viewport};scroll={scroll};view={state.VerticalViewSize};enabled={enabled};on={on}";
            if (!enabled || !on) return false;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                if (button.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var item))
                    ((ScrollItemPattern)item).ScrollIntoView();
                stableSamples = 0;
                return false;
            }
            if (bounds != lastBounds || scroll != lastScroll)
            {
                entered = false;
                lastBounds = bounds;
                lastScroll = scroll;
                stableSamples = 0;
            }
            stableSamples++;
            observation += $";stable={stableSamples};offscreen={button.Current.IsOffscreen}";
            if (stableSamples < 3) return false;
            if (state.VerticallyScrollable && (bounds.Top < viewport.Top + 12 || bounds.Bottom > viewport.Bottom - 12))
            {
                var extent = viewport.Height * (100 / state.VerticalViewSize - 1);
                var target = Math.Clamp(scroll + (bounds.Top - viewport.Top - viewport.Height / 4) * 100 / extent, 0, 100);
                if (double.IsFinite(target) && Math.Abs(target - scroll) > 0.01)
                {
                    observation += $";scrollTo={target}";
                    scroller.SetScrollPercent(ScrollPattern.NoScroll, target);
                    stableSamples = 0;
                    return false;
                }
            }
            if (!viewport.Contains(bounds) || button.Current.IsOffscreen) return false;
            var x = (int)(bounds.Left + bounds.Width / 2);
            var y = (int)(bounds.Top + bounds.Height / 2);
            var point = new System.Windows.Point(x, y);
            center = new Point(x, y);
            if (!WeekWindowAt(center))
            {
                if (stableSamples == 3) LogWeekWindows("before activation", center, true);
                if (GetForegroundWindow() != _process!.MainWindowHandle)
                    observation += $";activated={SetForegroundWindow(_process.MainWindowHandle)}";
                entered = false;
                return false;
            }
            if (!entered || System.Windows.Forms.Cursor.Position != center || button.Current.ItemStatus != "pointer-over")
            {
                var outside = new Point((int)bounds.Left - 8, y);
                MoveWeekPointer(outside);
                Thread.Sleep(80);
                entered = false;
                var outsideCursor = System.Windows.Forms.Cursor.Position;
                var outsideStatus = button.Current.ItemStatus;
                observation += $";outside={outside};cursor={outsideCursor};status={outsideStatus};root={page.Current.ItemStatus}";
                if (outsideCursor != outside || outsideStatus == "pointer-over") return false;
                MoveWeekPointer(center);
                Thread.Sleep(100);
                entered = true;
            }
            var cursor = System.Windows.Forms.Cursor.Position;
            observation += $";point={point};cursor={cursor};target={string.Join(',', button.GetRuntimeId())};root={page.Current.ItemStatus}";
            if (!viewport.Contains(point) || cursor != center || !WeekWindowAt(center)) return false;
            var hit = AutomationElement.FromPoint(point);
            var over = button.Current.ItemStatus == "pointer-over";
            observation += $";winuiOver={over};hit=";
            if (!over && !loggedMiss)
            {
                loggedMiss = true;
                LogWeekWindows("first missed hover", center);
                Console.WriteLine($"Synthetic week first miss: {observation}{hit?.Current.ControlType.ProgrammaticName}");
            }
            // Only accept the native host when WinUI routed the pointer to this exact button.
            var hostPane = hit is not null && hit.Current.ControlType == ControlType.Pane
                && hit.Current.ProcessId == button.Current.ProcessId && hit.Current.BoundingRectangle.Contains(point);
            for (var depth = 0; hit is not null && depth < 32; depth++)
            {
                var runtime = hit.GetRuntimeId();
                observation += $" {hit.Current.ControlType.ProgrammaticName}(pid={hit.Current.ProcessId},id={string.Join(',', runtime)},bounds={hit.Current.BoundingRectangle})";
                if (runtime.SequenceEqual(button.GetRuntimeId())) return over;
                if (depth == 0 && hostPane) return over;
                hit = TreeWalker.RawViewWalker.GetParent(hit);
            }
            return false;
        }
        try
        {
            Wait(PointAtLayer, "Point to the enabled change layer after scrolling stops");
            Console.WriteLine("Synthetic layer hover: " + observation);
            Capture(theme + "-week-layer-hover");
            Wait(PointAtLayer, "The pointer still hits the change layer before pressing");
            Console.WriteLine("Synthetic layer press: " + observation);
            Require(WeekWindowAt(center) && System.Windows.Forms.Cursor.Position == center,
                "The foreground timetable owns the mouse point at press");
            SendWeekMouse(0x0002);
            try { Capture(theme + "-week-layer-pressed"); }
            finally { SendWeekMouse(0x0004); }
            Wait(() => Find(layerId)?.Current.Name.Contains("オフ") == true && Find("timetable-change-0") is not null,
                "The layer can be hidden without losing the list");
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException)
        {
            Console.Error.WriteLine("Synthetic layer unresolved: " + observation);
            LogWeekWindows("failure", center, true);
            try { Capture(theme + "-week-layer-unresolved"); }
            catch (InvalidOperationException captureError) { Console.Error.WriteLine("Synthetic layer capture: " + captureError.Message); }
            ProbeWeekPointer("other button", "timetable-display-options");
            Thread.Sleep(1000);
            ProbeWeekPointer("delayed", layerId);
            throw;
        }
        Capture(theme + "-week-layer-off");
        Invoke("timetable-layer-changes");
        Wait(() => Find("timetable-layer-changes")?.Current.Name.Contains("オン") == true, "The layer is restored");
        Resize((int)original.Width);
    }

    private static int CapturePages(string executable, string root)
    {
        if (Path.GetFullPath(root) != Path.GetFullPath(Environment.GetEnvironmentVariable("TAKUPOKE_DATA_ROOT") ?? ""))
            throw new InvalidOperationException("Captures require the isolated synthetic app root.");
        if (SetThreadDpiAwarenessContext((nint)(-4)) == 0) throw new InvalidOperationException("Cannot enable physical screenshot coordinates.");
        using var accessibility = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Accessibility");
        var previousScale = accessibility.GetValue("TextScaleFactor");
        var previousKind = previousScale is null ? RegistryValueKind.DWord : accessibility.GetValueKind("TextScaleFactor");
        try
        {
        SetTextScale(accessibility, 100);
        var monday = EventWeekStart(SchoolDate.InJapan(DateTimeOffset.UtcNow));
        foreach (var theme in new[] { "Light", "Dark" })
        {
            Environment.SetEnvironmentVariable("TAKUPOKE_TEST_THEME", theme);
            SeedAsync(root).GetAwaiter().GetResult();
            SeedReviewDetails(root, monday).GetAwaiter().GetResult();
            SeedDepartmentSyllabusAsync(root, "架空科目甲（正式名称）").GetAwaiter().GetResult();
            Start(executable);
            try
            {
                Capture(theme + "-home");
                CaptureSyllabus(theme);
                Navigate("links"); Capture(theme + "-links"); CheckLinkGlyph(); CheckLinkColumns(theme);
                Invoke(WaitElement("link-menu-fake-study")); Capture(theme + "-link-menu");
                // Invoke an action that safely closes the menu without visiting a URL.
                Invoke(ByName("お気に入りに追加", ControlType.MenuItem));
                OpenLessonWeek(monday); Capture(theme + "-timetable");
                CheckWeekPane(theme, monday);
                Invoke(WaitElement("timetable-classes")); Capture(theme + "-class-picker"); Invoke(ByName("キャンセル"));
                Navigate("settings"); Capture(theme + "-settings");
                foreach (var child in new[] { "materials", "account", "events", "notifications", "about", "help", "setup" })
                {
                    Navigate("settings"); Invoke(WaitElement("settings-" + child));
                    Wait(() => Find("page-" + child) is not null, "capture " + child); Capture(theme + "-" + child);
                    if (child == "materials")
                    {
                        WaitElement("files-summary");
                        Wait(() => AdjacentButtons("select-material-Timetable", "material-details-Timetable"), "File actions sit next to each other");
                        Capture(theme + "-material-actions");
                        Invoke("suspend-automatic-refresh"); WaitElement("automatic-refresh-paused");
                        Capture(theme + "-materials-paused");
                        Invoke("suspend-automatic-refresh"); WaitElement("files-automatic-checks");
                        Invoke("material-details-Changes"); WaitElement("page-material-Changes");
                        Enter("materials-school-year", "9999");
                        Wait(() => Shows("西暦1900〜9998の学校年度を入力してください。"), "The fallback year is checked in the detail");
                        Capture(theme + "-changes-invalid-year");
                        Enter("materials-school-year", "");
                    }
                    if (child == "about")
                    {
                        Require(Shows("バージョン") && Shows("ビルド"), "Version and build have separate labels.");
                        Invoke("about-privacy");
                        Wait(() => Shows("運営者と問い合わせ先") && !Shows("## 運営者と問い合わせ先"), "Document headings are formatted");
                        Capture(theme + "-privacy"); Confirm();
                    }
                    if (child == "help")
                    {
                        Invoke("はじめに");
                        Wait(() => Shows("1. データを取得する") && Shows("4. クラスを選ぶ") && Shows("6. 学校行事を取得する"), "Setup help has distinct sections");
                        Capture(theme + "-help-setup"); Confirm();
                    }
                    if (child == "setup")
                    {
                        Invoke("setup-next"); WaitElement("setup-onedrive"); WaitElement("setup-file-list"); Capture(theme + "-setup-onedrive");
                        Invoke("setup-next"); WaitElement("select-material-Timetable"); Capture(theme + "-setup-files");
                        Invoke("setup-next"); WaitElement("setup-class"); Capture(theme + "-setup-class");
                        Invoke("setup-next"); WaitElement("setup-notifications"); Capture(theme + "-setup-notifications");
                        Invoke("setup-enable"); Wait(() => Shows("通知の状態") && Find("setup-enable") is null, "Notification types are available after enabling");
                        Capture(theme + "-setup-notification-options");
                        Invoke("setup-next"); WaitElement("setup-events"); Capture(theme + "-setup-events");
                        Invoke("setup-next"); WaitElement("page-home");
                    }
                    if (child == "account")
                    {
                        foreach (var kind in new[] { DataSet.Links, DataSet.Syllabus, DataSet.Times })
                        {
                            Invoke("shared-details-" + kind); WaitElement("shared-detail-status");
                            if (kind == DataSet.Links) Require(Shows("公開リンク") && Shows("学内限定のリンク") && Shows("件数"), "The links detail separates the two lists.");
                            if (kind == DataSet.Times) Require(Shows("08:50〜09:35") && Shows("1限"), "The time and period are separate fields");
                            Capture(theme + "-data-" + kind); Invoke(ByName("閉じる"));
                            Wait(() => Find("shared-detail-status") is null, "Data detail closed");
                        }
                    }
                    if (child == "events")
                    {
                        Enter("events-school-year", "9999");
                        Wait(() => Shows("西暦1900〜9998の学校年度を入力してください。"), "Invalid years are rejected");
                        Capture(theme + "-events-invalid");
                        Invoke("back-settings"); Invoke("settings-status");
                        Wait(() => Find("status-events")?.Current.Name.Contains("学校年度を確認してください") == true, "Status uses the invalid event year");
                        Capture(theme + "-status-invalid-year");
                        Invoke("status-events"); Invoke("status-open-events");
                        Enter("events-school-year", "");
                        Wait(() => Shows("行事データの最終更新") && Shows("行事データの更新確認"), "The year shows both event timestamps");
                        Invoke("events-details-" + SchoolDate.InJapan(DateTimeOffset.UtcNow).SchoolYear());
                        Wait(() => Shows("年度の期間") && Shows("行事データの更新確認") && Shows("行事データの最終更新"), "The selected year has a period and both event timestamps");
                        Capture(theme + "-events-detail"); Invoke(ByName("閉じる"));
                    }
                }
                Navigate("settings"); Invoke(WaitElement("settings-materials")); Invoke(WaitElement("material-details-Timetable"));
                Wait(() => Find("page-material-Timetable") is not null, "capture material details"); Capture(theme + "-material-details");
                Invoke(WaitElement("analysis-Timetable")); Wait(() => Find("page-analysis-Timetable") is not null, "capture analysis"); Capture(theme + "-analysis");
                var lessonRow = Read(() => Identified("架空科目甲").FirstOrDefault(element => element.Current.ControlType == ControlType.Button), "a regular analysis row");
                Require(lessonRow.Current.Name.Contains("架空教員甲 / 架空教室甲"), "The regular analysis row separates teacher and room.");
                Invoke(lessonRow);
                Wait(() => Shows("授業詳細") && Shows("PDFの記載名"), "The regular lesson opens its original PDF names");
                ((ExpandCollapsePattern)WaitElement("analysis-pdf-names").GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                Wait(() => Shows("科目") && Shows("架空科目甲"), "The printed subject has its own label");
                Capture(theme + "-analysis-lesson"); Confirm();
                Navigate("settings");
                var window = _window!.Current.BoundingRectangle;
                Require(SetWindowPos(_process!.MainWindowHandle, 0, (int)window.Left, (int)window.Top, 680, 680, 0x0044), "Resize the review window");
                Capture(theme + "-settings-narrow"); Navigate("timetable"); Capture(theme + "-timetable-narrow");
            }
            finally { Stop(); }
        }
        foreach (var (theme, percent) in new[] { ("Light", 200), ("Dark", 150), ("Dark", 200) })
        {
            SetTextScale(accessibility, percent);
            Environment.SetEnvironmentVariable("TAKUPOKE_TEST_THEME", theme);
            Start(executable);
            try
            {
                OpenLessonWeek(monday);
                Wait(() =>
                {
                    var match = System.Text.RegularExpressions.Regex.Match(WaitElement("timetable-grid-scroller").Current.Name, @"; textScale=([^;]+);");
                    return match.Success && double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var actual) && Math.Abs(actual - percent / 100.0) < 0.01;
                }, "The app receives the real Windows text scale " + percent);
                Capture(theme + "-" + percent + "-timetable");
                // UIA bounds can be clipped by the outer page viewport. Keep the
                // original screenshot, then reveal the whole cell before measuring
                // its internal padding, including when an advisory precedes it.
                var viewport = VisiblePageBounds();
                var initialCell = WaitElement("timetable-time-1").Current.BoundingRectangle;
                var pageScroll = (ScrollPattern)WaitElement("page-scroller").GetCurrentPattern(ScrollPattern.Pattern);
                var scrollState = pageScroll.Current;
                Require(!initialCell.IsEmpty && initialCell.Height > 0 && viewport.Height > 0,
                    "The enlarged clock cell and viewport have real positive geometry");
                if (scrollState.VerticallyScrollable)
                {
                    var extent = viewport.Height * (100 / scrollState.VerticalViewSize - 1);
                    Require(double.IsFinite(extent) && extent > 0, "The measured page scroll extent is finite");
                    var offset = extent * scrollState.VerticalScrollPercent / 100;
                    var target = Math.Clamp(offset + initialCell.Top - viewport.Top - 12, 0, extent);
                    pageScroll.SetScrollPercent(ScrollPattern.NoScroll, target / extent * 100);
                }
                Wait(() =>
                {
                    var current = WaitElement("timetable-time-1").Current.BoundingRectangle;
                    var view = VisiblePageBounds();
                    return !current.IsEmpty && current.Width > 0 && current.Height > 0 && view.Contains(current);
                }, "The enlarged clock cell is fully inside the actual page viewport");
                var clock = WaitElement("timetable-clock-label-1").Current.BoundingRectangle;
                var cell = WaitElement("timetable-time-1").Current.BoundingRectangle;
                Console.WriteLine($"SYNTHETIC_CLOCK_PADDING percent={percent};clock={clock};cell={cell};viewport={VisiblePageBounds()}");
                Require(clock.Left >= cell.Left + 11 && clock.Right <= cell.Right - 11 && clock.Bottom <= cell.Bottom - 9,
                    "Timetable clocks retain padding at enlarged Windows text sizes");
                Navigate("links"); SetSearch("リンク"); Wait(() => Shows("検索結果"), "Search at enlarged text size");
                Capture(theme + "-" + percent + "-link-search");
                CaptureSyllabus(theme + "-" + percent);
                Navigate("learning");
                Wait(() => StackedButtons("learning-syllabus", "learning-links") && AlignedWithSearch("learning-syllabus", "learning-links"),
                    "Large texts put the buttons below each other, as wide as the search box");
                Navigate("settings"); Capture(theme + "-" + percent + "-settings");
                Invoke(WaitElement("settings-materials")); Capture(theme + "-" + percent + "-materials");
                var window = _window!.Current.BoundingRectangle;
                Require(SetWindowPos(_process!.MainWindowHandle, 0, (int)window.Left, (int)window.Top, 680, 680, 0x0044), "Resize the enlarged review window");
                Navigate("settings"); Capture(theme + "-" + percent + "-settings-narrow");
                OpenSetting("setup"); Invoke("setup-next"); WaitElement("setup-file-list");
                Capture(theme + "-" + percent + "-setup-onedrive-narrow");
                var page = (ScrollPattern)WaitElement("page-scroller").GetCurrentPattern(ScrollPattern.Pattern);
                page.SetScrollPercent(ScrollPattern.NoScroll, 42);
                Capture(theme + "-" + percent + "-setup-shortcut-narrow");
                page.SetScrollPercent(ScrollPattern.NoScroll, 68);
                Capture(theme + "-" + percent + "-setup-destination-narrow");
                page.SetScrollPercent(ScrollPattern.NoScroll, 100);
                Wait(() => Visible("setup-later"), "OneDrive setup scrolls to the end");
                Capture(theme + "-" + percent + "-setup-sync-narrow");
                Invoke("setup-later"); WaitElement("page-home");
                OpenSetting("status"); WaitElement("status-events"); Capture(theme + "-" + percent + "-status-narrow");
                OpenSetting("materials"); Capture(theme + "-" + percent + "-materials-narrow"); Invoke("material-details-Changes"); WaitElement("materials-school-year");
                Capture(theme + "-" + percent + "-changes-narrow");
                OpenSetting("about"); WaitElement("about-privacy"); Capture(theme + "-" + percent + "-about-narrow");
                Navigate("timetable"); Capture(theme + "-" + percent + "-timetable-narrow");
            }
            finally { Stop(); }
        }
        }
        finally
        {
            if (previousScale is null) accessibility.DeleteValue("TextScaleFactor", false);
            else accessibility.SetValue("TextScaleFactor", previousScale, previousKind);
            BroadcastTextScale();
            Environment.SetEnvironmentVariable("TAKUPOKE_TEST_THEME", null);
        }
        return 0;
    }

    private static void SetTextScale(RegistryKey key, int value)
    { key.SetValue("TextScaleFactor", value, RegistryValueKind.DWord); BroadcastTextScale(); }
    private static void BroadcastTextScale() => SendMessageTimeout((nint)0xffff, 0x001a, 0, "Accessibility", 0x0002, 1000, out _);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint parameter, string value, uint flags, uint timeout, out nuint result);

    private static async Task SeedReviewDetails(string root, DateOnly monday)
    {
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        var lease = await store.BeginAsync(); var now = DateTimeOffset.UtcNow;
        await store.WriteAsync(lease, "api.times", new SavedTimes(new string('A', 43), now,
            new ScheduleTimes(1, [new(monday.Iso(), ScheduleTimes.Normal.OrderBy(pair => pair.Key)
                .Select(pair => new PeriodTime(pair.Key, pair.Value.Start, pair.Value.End)).ToArray())]).Validated()));
        var fileList = new LinkItem("fake-files", "fake-files-group", "デンパポータル ファイル一覧",
            "https://example.invalid/files", "blue", false, 1, false, 0, [], "架空ファイル一覧");
        await store.WriteAsync(lease, "api.links.public", new SavedLinks(new("v2", "sha256-" + new string('a', 64),
            [new("fake-files-group", "架空資料", 2, [fileList])], "public"), "\"fake-public\"", now, new string('A', 43)));
        // Review screenshots show complete, entirely fictional input states.
        // Main regressions independently delete their source to check retention.
        var bytes = new byte[] { 0x50, 0x4b, 0x03, 0x04 }.Concat(Encoding.UTF8.GetBytes("Entirely fictional accepted change-list fixture.")).ToArray();
        var path = Path.Combine(root, "fictional-current-changes.xlsx");
        await File.WriteAllBytesAsync(path, bytes);
        using var content = await new FileSourceReader(new WindowsFileIdentity()).ReadAsync(path, MaterialKind.Changes, null);
        var source = new SourceRecord(Guid.NewGuid().ToString("N"), MaterialKind.Changes, path,
            content.Identity, "架空の時間割変更.xlsx", NotificationDiff.Digest(bytes), bytes.Length, now, now, content.ModifiedAt);
        await store.WriteAsync(lease, "acquisition.Changes", new MaterialAttempt(now, null, false, source.Digest));
        await store.WriteAsync(lease, "attempt.Changes", new MaterialAttempt(now, null, true, source.Digest, lease.Period.SchoolYear, ParserVersion: XlsxChangeReader.Version));
        await store.SaveOriginalAsync(lease, source, bytes);
        var today = SchoolDate.InJapan(now);
        await store.SaveAnalysisAsync(lease, new(source.Id, source.Kind, XlsxChangeReader.Version, source.Digest, source.OriginalName, now, lease.Period.SchoolYear, Changes: [new(monday.Iso(), "3_IT", "1~2", "", "架空の実習科目（長い名称の折り返し確認）", "架空の担当教員", "架空の実習室", "補講", "完全に架空の授業変更", "架空の授業変更")]));
        var events = SchoolEvents(today, lease.Period.SchoolYear, [new(monday.Iso(), monday.Iso(), "架空の行事メモ", "行事メモ")]);
        await new PublicEventsStore(root).SaveAsync(new(now, events, "\"fake-api-etag\"", UpdatedAt: now.AddDays(-1)));
        await new PreferencesStore(root).SaveAsync(new() { SelectedClasses = ["3_IT"], ChangeRange = ChangeRange.Week, MainColor = "default", SetupCompleted = true });
    }

    private static int CaptureStoreListingPages(string executable, string root)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted"
            || Path.GetFullPath(root) != Path.GetFullPath(Environment.GetEnvironmentVariable("TAKUPOKE_DATA_ROOT") ?? ""))
            throw new InvalidOperationException("Store listing captures require an isolated GitHub-hosted fixture.");
        if (SetThreadDpiAwarenessContext((nint)(-4)) == 0)
            throw new InvalidOperationException("Cannot enable physical screenshot coordinates.");
        if (!SystemParametersInfo(0x0030, 0, out var work, 0) || work.Right - work.Left < 1632 || work.Bottom - work.Top < 932)
            throw new InvalidOperationException("Store listing captures require a larger physical desktop.");
        using var accessibility = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Accessibility");
        var previousScale = accessibility.GetValue("TextScaleFactor");
        var previousKind = previousScale is null ? RegistryValueKind.DWord : accessibility.GetValueKind("TextScaleFactor");
        try
        {
            SetTextScale(accessibility, 100);
            var monday = EventWeekStart(SchoolDate.InJapan(DateTimeOffset.UtcNow));
            foreach (var theme in new[] { "Light", "Dark" })
            {
                Environment.SetEnvironmentVariable("TAKUPOKE_TEST_THEME", theme);
                SeedAsync(root).GetAwaiter().GetResult();
                SeedReviewDetails(root, monday).GetAwaiter().GetResult();
                Start(executable);
                try
                {
                    Require(SetWindowPos(_process!.MainWindowHandle, 0, work.Left + 16, work.Top + 16, 1600, 900, 0x0044), "Position the Store listing window");
                    Wait(() => _window!.Current.BoundingRectangle.Width >= 1590 && _window.Current.BoundingRectangle.Height >= 890, "The Store listing window is arranged at native size");
                    Capture("Store-" + theme + "-home", true);
                    Navigate("links"); Capture("Store-" + theme + "-links", true);
                    OpenLessonWeek(monday); Capture("Store-" + theme + "-timetable", true);
                    Navigate("settings"); Capture("Store-" + theme + "-settings", true);
                    Invoke(WaitElement("settings-materials")); Capture("Store-" + theme + "-materials", true);
                }
                finally { Stop(); }
            }
        }
        finally
        {
            if (previousScale is null) accessibility.DeleteValue("TextScaleFactor", false);
            else accessibility.SetValue("TextScaleFactor", previousScale, previousKind);
            BroadcastTextScale();
            Environment.SetEnvironmentVariable("TAKUPOKE_TEST_THEME", null);
        }
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out StoreCaptureBounds bounds, int size);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct StoreCaptureBounds
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private static void Capture(string name, bool storeListing = false)
    {
        // The mode is reachable only through the offline fixture command. Capture
        // only our own visible app window; never the surrounding desktop or pickers.
        if (Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE") != "1" || _process is null || _window is null)
            throw new InvalidOperationException("Synthetic screenshots must remain isolated.");
        Thread.Sleep(250);
        var bounds = _window.Current.BoundingRectangle;
        if (storeListing)
        {
            if (DwmGetWindowAttribute(_process.MainWindowHandle, 9, out var frame, System.Runtime.InteropServices.Marshal.SizeOf<StoreCaptureBounds>()) != 0)
                throw new InvalidOperationException("Cannot query the visible Store window frame.");
            bounds = new System.Windows.Rect(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
            if (bounds.Width < 1366 || bounds.Height < 768)
                throw new InvalidOperationException("Store screenshots must meet the native desktop size requirements.");
        }
        if (!SystemParametersInfo(0x0030, 0, out var work, 0) || bounds.Left < work.Left || bounds.Top < work.Top
            || bounds.Right > work.Right + 1 || bounds.Bottom > work.Bottom + 1)
            throw new InvalidOperationException("The app is outside the review desktop.");
        using var image = new Bitmap((int)bounds.Width, (int)bounds.Height);
        using (var graphics = Graphics.FromImage(image))
            graphics.CopyFromScreen((int)bounds.Left, (int)bounds.Top, 0, 0, image.Size, CopyPixelOperation.SourceCopy);
        using var stream = new MemoryStream(); image.Save(stream, ImageFormat.Png);
        var bytes = stream.ToArray(); var encoded = Convert.ToBase64String(bytes);
        Console.WriteLine($"TAKUPOKE_UI_IMAGE BEGIN {name} {Convert.ToHexStringLower(SHA256.HashData(bytes))} {bytes.Length}");
        const int chunkLength = 6000;
        var chunks = (encoded.Length + chunkLength - 1) / chunkLength;
        for (var index = 0; index < chunks; index++)
            Console.WriteLine($"TAKUPOKE_UI_IMAGE DATA {name} {index} {encoded.Substring(index * chunkLength, Math.Min(chunkLength, encoded.Length - index * chunkLength))}");
        Console.WriteLine($"TAKUPOKE_UI_IMAGE END {name} {chunks}");
    }
}
