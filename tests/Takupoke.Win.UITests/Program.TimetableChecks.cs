using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using Microsoft.Win32;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Materials;
using Takupoke.Win.Platform;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Win.UITests;

internal static partial class Program
{
    private static void CheckSinglePeriodCancellationClock(string executable, string originalRoot)
    {
        Stop();
        var originalEnvironment = Environment.GetEnvironmentVariable("TAKUPOKE_DATA_ROOT");
        var preferencesPath = Path.Combine(originalRoot, "preferences.json");
        var preferenceBytes = File.ReadAllBytes(preferencesPath);
        var personal = new PreferencesStore(originalRoot).LoadAsync().GetAwaiter().GetResult();
        var root = Path.Combine(Path.GetDirectoryName(originalRoot)!, "fictional-cancellation-clock-ui-" + Guid.NewGuid().ToString("N"));
        try
        {
        Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", root);
        SeedAsync(root).GetAwaiter().GetResult();
        new PreferencesStore(root).SaveAsync(personal).GetAwaiter().GetResult();
        var today = SchoolDate.InJapan(DateTimeOffset.UtcNow);
        var day = LessonWeekStart(today);
        PrepareCancellationClockAsync(root, day).GetAwaiter().GetResult();
        Start(executable); OpenLessonWeek(day);
        var prefix = $"lesson-week-{day.Iso()}-3_IT-1-1-cancelled-";
        AutomationElement? card = null;
        Wait(() => (card = _window!.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
            .Cast<AutomationElement>().FirstOrDefault(item => item.Current.AutomationId.StartsWith(prefix, StringComparison.Ordinal))) is not null,
            "The real parsed single-period cancellation is displayed");
        if (card!.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        Wait(() => !card.Current.IsOffscreen, "The cancellation card is visible");
        var clock = card.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.NameProperty, "08:50～09:35")));
        Require(clock is not null, "A known single cancellation clock is actual card text, including when the shared clock exists");
        Require(!clock!.Current.IsOffscreen && card.Current.BoundingRectangle.Contains(clock.Current.BoundingRectangle),
            "The rendered cancellation clock fits inside the measured card");
        Require(card.Current.Name.Contains("08:50～09:35", StringComparison.Ordinal),
            "The cancellation accessible label retains its known clock");
        }
        finally
        {
            try { Stop(); }
            finally
            {
                Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", originalEnvironment);
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }
        Require(Environment.GetEnvironmentVariable("TAKUPOKE_DATA_ROOT") == originalEnvironment
            && File.ReadAllBytes(preferencesPath).SequenceEqual(preferenceBytes),
            "The dedicated cancellation fixture preserves the caller root and personal preferences");
    }

    private static async Task PrepareCancellationClockAsync(string root, DateOnly day)
    {
        var preferences = new PreferencesStore(root);
        await preferences.SaveAsync((await preferences.LoadAsync()) with {
            SelectedClasses = ["3_IT"], IncludesChanges = true, ChangeRange = ChangeRange.Week, DefaultSchoolYear = day.SchoolYear().ToString() });
        var bytes = Takupoke.Testing.FictionalChangeWorkbook.Create(sheet => {
            System.Xml.Linq.XNamespace ns = Takupoke.Testing.FictionalChangeWorkbook.Namespace;
            var rows = sheet.Descendants(ns + "sheetData").Single();
            foreach (var old in rows.Elements(ns + "row").Skip(1).ToArray()) old.Remove();
            var values = new[] { "3", "IT", $"{day.Month}/{day.Day}",
                new[] { "日", "月", "火", "水", "木", "金", "土" }[(int)day.DayOfWeek], "1", "休講", "架空取消科目A" };
            rows.Add(new System.Xml.Linq.XElement(ns + "row", new System.Xml.Linq.XAttribute("r", 2),
                values.Select((value, index) => new System.Xml.Linq.XElement(ns + "c",
                    new System.Xml.Linq.XAttribute("r", $"{(char)('A' + index)}2"), new System.Xml.Linq.XAttribute("t", "inlineStr"),
                    new System.Xml.Linq.XElement(ns + "is", new System.Xml.Linq.XElement(ns + "t", value))))));
        });
        var path = Path.Combine(root, "fictional-cancellation-clock.xlsx"); await File.WriteAllBytesAsync(path, bytes);
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        var result = await new MaterialCoordinator(store, new(new WindowsFileIdentity())).SelectAsync(MaterialKind.Changes, path, day.SchoolYear());
        Require(result.Parsed && result.Error is null, "The fictional cancellation passes the real XLSX parser");
        var lease = await store.BeginAsync();
        var analysis = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes");
        Require(analysis!.Changes!.Single().IsCancellation, "The parsed record is a cancellation");
        await store.WriteAsync(lease, "api.times", new SavedTimes(new string('A', 43), DateTimeOffset.UtcNow, new(1, [])));
    }

    private static bool Visible(string id) => Find(id) is { } element && !element.Current.IsOffscreen;
    private static AutomationElement[] FindLessons(string subject) => _window?.FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>()
        .Where(element => element.Current.Name.Contains(subject, StringComparison.Ordinal)).ToArray() ?? [];
    private static void CheckLessonFocusAcrossClock()
    {
        AutomationElement[] lessons = [];
        Wait(() => (lessons = FindLessons("架空科目甲")).Length == 5, "The synthetic subject appears on all five weekdays");
        var ids = lessons.Select(lesson => lesson.Current.AutomationId).Order(StringComparer.Ordinal).ToArray();
        Require(ids.All(id => id.Length > 0) && ids.Distinct(StringComparer.Ordinal).Count() == 5,
            "The same subject on different weekdays has five stable unique automation IDs.");
        var laterDay = WaitElement(ids[1]);
        if (laterDay.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        laterDay.SetFocus();
        Wait(() => Find(ids[1])?.Current.HasKeyboardFocus == true, "The Tuesday lesson receives keyboard focus");
        var previousGrid = WaitElement("timetable-grid-scroller").GetRuntimeId();
        var elapsed = Stopwatch.StartNew();
        Wait(() => elapsed.Elapsed >= TimeSpan.FromSeconds(16)
            && Find("timetable-grid-scroller") is { } current && !current.GetRuntimeId().SequenceEqual(previousGrid),
            "A real periodic clock redraw occurs after focusing a later-day lesson");
        Wait(() => Find(ids[1])?.Current.HasKeyboardFocus == true,
            "Clock redraw preserves focus on the same Tuesday lesson rather than the Monday subject");
        Require(FindLessons("架空科目甲").Select(lesson => lesson.Current.AutomationId).Order(StringComparer.Ordinal).SequenceEqual(ids),
            "Clock redraw retains the same unique weekday lesson IDs.");
    }
    private static void CheckTimetableMenuAcrossClock(string root, string preferences)
    {
        var clockProbe = Path.Combine(root, "offline-clock-ticks.txt");
        Wait(() => File.Exists(clockProbe), "The isolated clock tick probe is available");
        var previousValue = SavedIncludesChanges(preferences);
        Console.WriteLine("Synthetic timetable menu: open-before-clock");
        OpenDisplayMenu(root);
        var option = ByName("時間割変更を反映", ControlType.MenuItem);
        var menuId = option.GetRuntimeId();
        var previousGrid = WaitElement("timetable-grid-scroller").GetRuntimeId();
        var previousTick = ReadProbe(clockProbe);
        var elapsed = Stopwatch.StartNew();
        Wait(() => elapsed.Elapsed >= TimeSpan.FromSeconds(16) && ReadProbe(clockProbe) != previousTick,
            "The clock ticks while the timetable display menu remains open");
        option = ByName("時間割変更を反映", ControlType.MenuItem);
        Require(!option.Current.IsOffscreen && option.Current.IsEnabled && option.GetRuntimeId().SequenceEqual(menuId),
            "Periodic clock updates retain the original visible display menu item.");
        Require(WaitElement("timetable-grid-scroller").GetRuntimeId().SequenceEqual(previousGrid),
            "The timetable defers its periodic redraw while the display menu is open.");
        ActivateDisplayMenuOption(option, previousValue);
        Wait(() => SavedIncludesChanges(preferences) != previousValue, "The retained display menu option remains selectable and saves its value");
        Wait(() => DisplayMenuEvents(root) is var events && events.Opened > 0 && events.Opened == events.Closed,
            "The real display flyout Closed event completes before the next open operation");
        // Saving can precede the native close animation. Observe closure
        // before one new open operation; never invoke again to rescue it.
        Wait(() => _window!.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "時間割変更を反映"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
            is not { } item || item.Current.IsOffscreen,
            "The selected display menu closes before opening it to restore the preference");
        Console.WriteLine("Synthetic timetable menu: open-to-restore");
        OpenDisplayMenu(root);
        ActivateDisplayMenuOption(ByName("時間割変更を反映", ControlType.MenuItem), !previousValue);
        Wait(() => SavedIncludesChanges(preferences) == previousValue, "The menu regression restores the original display preference");
    }
    private static void OpenDisplayMenu(string root)
    {
        var before = (Opened: -1, Closed: -1);
        Wait(() => (before = DisplayMenuEvents(root)) is var events
            && events.Opened >= 0 && events.Opened == events.Closed,
            "The previous display flyout is closed before opening it once.");
        Invoke("timetable-display-options");
        Wait(() => DisplayMenuEvents(root) == (before.Opened + 1, before.Closed),
            "The real display flyout Opened event follows the one native open operation");
    }
    private static (int Opened, int Closed) DisplayMenuEvents(string root)
    {
        var path = Path.Combine(root, "offline-display-lifecycle.txt");
        if (!File.Exists(path)) return (0, 0);
        var text = ReadProbe(path);
        if (text.Length == 0) return (-1, -1);
        var match = System.Text.RegularExpressions.Regex.Match(text, @"^pid=(\d+);opened=(\d+);closed=(\d+)$");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pid)) return (-1, -1);
        // A prior process's probe cannot establish this process's readiness.
        if (pid != _process!.Id) return (0, 0);
        return int.TryParse(match.Groups[2].Value, out var opened)
            && int.TryParse(match.Groups[3].Value, out var closed) ? (opened, closed) : (-1, -1);
    }
    private static void ActivateDisplayMenuOption(AutomationElement option, bool stored)
    {
        var before = Checked(option);
        Console.WriteLine($"Synthetic display option before activation: checked={before};stored={stored}");
        Require(before == stored && option.Current.IsEnabled && !option.Current.IsOffscreen,
            "The visible display menu agrees with its saved preference before activation.");
        Wait(() => GetWindowThreadProcessId(GetForegroundWindow(), out var owner) != 0
            && owner == _process!.Id, "The real foreground window belongs to the tested app before clicking");
        var point = new System.Windows.Point();
        try
        {
            Wait(() =>
            {
                var bounds = option.Current.BoundingRectangle;
                if (option.Current.IsOffscreen || !option.Current.IsEnabled || bounds.IsEmpty
                    || bounds.Width <= 0 || bounds.Height <= 0 || Checked(option) != stored) return false;
                point = new System.Windows.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)
                    || !System.Windows.Forms.SystemInformation.VirtualScreen.Contains((int)point.X, (int)point.Y)) return false;
                var hit = AutomationElement.FromPoint(point);
                if (hit.Current.ProcessId == _process!.Id && hit.Current.ControlType == ControlType.Pane
                    && hit.Current.NativeWindowHandle != 0
                    && GetAncestor((nint)hit.Current.NativeWindowHandle, 3) == _process.MainWindowHandle
                    && hit.Current.BoundingRectangle.Contains(bounds))
                {
                    // WinUI's native popup bridge can be the FromPoint leaf.
                    // Resolve the unique native menu item at this point within
                    // our app, retaining identity, geometry and ownership checks.
                    var items = _window!.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem))
                        .Cast<AutomationElement>().Where(item => !item.Current.IsOffscreen
                            && item.Current.IsEnabled && item.Current.BoundingRectangle.Contains(point)).ToArray();
                    if (items is [var only] && only.GetRuntimeId().SequenceEqual(option.GetRuntimeId())) return true;
                }
                for (var depth = 0; hit is not null && depth < 32; depth++)
                {
                    if (hit.GetRuntimeId().SequenceEqual(option.GetRuntimeId())) return true;
                    hit = TreeWalker.RawViewWalker.GetParent(hit);
                }
                return false;
            }, "The observed menu-item center hits the actual native item or its descendant");
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine($"Synthetic menu target: bounds={option.Current.BoundingRectangle};"
                + $"point={point};screen={System.Windows.Forms.SystemInformation.VirtualScreen};"
                + $"runtime={string.Join(',', option.GetRuntimeId())}");
            if (double.IsFinite(point.X) && double.IsFinite(point.Y))
            {
                var hit = AutomationElement.FromPoint(point);
                for (var depth = 0; hit is not null && depth < 12; depth++)
                {
                    Console.Error.WriteLine($"Synthetic menu hit: role={hit.Current.ControlType.ProgrammaticName};"
                        + $"pid={hit.Current.ProcessId};bounds={hit.Current.BoundingRectangle};"
                        + $"runtime={string.Join(',', hit.GetRuntimeId())}");
                    hit = TreeWalker.RawViewWalker.GetParent(hit);
                }
            }
            try { Capture("display-menu-unresolved"); }
            catch (InvalidOperationException) { Console.Error.WriteLine("Synthetic menu capture: app outside capture bounds"); }
            throw;
        }
        Console.WriteLine($"Synthetic display click point: x={point.X};y={point.Y}");
        if (!SetCursorPos((int)point.X, (int)point.Y))
            throw new InvalidOperationException("The menu test pointer could not be positioned.");
        // One physical click at the observed native item. Never retry the action
        // or set its ToggleState; the existing Click handler must persist it.
        MouseEvent(0x0002, 0, 0, 0, 0);
        MouseEvent(0x0004, 0, 0, 0, 0);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
    private static bool SavedIncludesChanges(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return !document.RootElement.TryGetProperty("includesChanges", out var value) || value.GetBoolean();
    }
}
