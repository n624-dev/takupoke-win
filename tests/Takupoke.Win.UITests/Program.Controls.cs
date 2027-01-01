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
    private static void Start(string executable, bool resumeSetup = false)
    {
        _process = Process.Start(new ProcessStartInfo(Path.GetFullPath(executable)) { UseShellExecute = false }) ?? throw new InvalidOperationException("App did not start.");
        Wait(() =>
        {
            _process.Refresh();
            if (_process.HasExited) throw new InvalidOperationException($"App exited before its window was available (0x{_process.ExitCode:X8}).");
            if (_process.MainWindowHandle == 0) return false;
            if (!SystemParametersInfo(0x0030, 0, out var work, 0)) throw new InvalidOperationException("The test desktop work area could not be queried.");
            if (!SetWindowPos(_process.MainWindowHandle, 0, work.Left, work.Top, Math.Min(1150, work.Right - work.Left), Math.Min(820, work.Bottom - work.Top), 0x0044))
                throw new InvalidOperationException("The isolated app could not be positioned on the test desktop.");
            _window = AutomationElement.FromHandle(_process.MainWindowHandle); return _window is not null;
        }, "WinUI window");
        if (resumeSetup) Wait(() => Find("page-setup") is not null && Find("setup-onedrive") is not null, "Resume OneDrive setup after restart");
        else Wait(() => Find("page-home") is not null && Find("refresh-home")?.Current.IsEnabled == true, "app initialization");
    }
    private static void Stop()
    {
        if (_process is null) return;
        try { if (!_process.HasExited) { _process.Kill(true); _process.WaitForExit(5000); } }
        finally { _process.Dispose(); _process = null; _window = null; }
    }
    private static System.Windows.Rect VisiblePageBounds()
    {
        var bounds = System.Windows.Rect.Empty;
        Wait(() => TryMeasuredPageBounds(out bounds), "The arranged page viewport is available through the isolated layout probe");
        return bounds;
    }
    private static bool TryMeasuredPageBounds(out System.Windows.Rect bounds)
    {
        bounds = System.Windows.Rect.Empty;
        // The outer ScrollViewer peer includes unclipped content in its UIA
        // height. The fake-data app probe reports the arranged viewport in
        // logical pixels; convert that actual size to physical UIA pixels.
        if (Find("timetable-grid-scroller") is not { } table || Find("page-scroller") is not { } page) return false;
        var geometry = table.Current.Name;
        if (!geometry.StartsWith("Synthetic layout: ", StringComparison.Ordinal)) return false;
        var measuredPage = System.Text.RegularExpressions.Regex.Match(geometry, @"; page=([^,;]+),([^;]+);");
        var measuredScale = System.Text.RegularExpressions.Regex.Match(geometry, @"; scale=([^;]+)$");
        bool Number(string text, out double value) => double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value > 0;
        if (!measuredPage.Success || !measuredScale.Success
            || !Number(measuredPage.Groups[1].Value, out var width)
            || !Number(measuredPage.Groups[2].Value, out var height)
            || !Number(measuredScale.Groups[1].Value, out var scale)) return false;
        var origin = page.Current.BoundingRectangle;
        if (origin.IsEmpty) return false;
        bounds = System.Windows.Rect.Intersect(new System.Windows.Rect(origin.Left, origin.Top, width * scale, height * scale),
            _window!.Current.BoundingRectangle);
        return !bounds.IsEmpty;
    }
    private static AutomationElement? Find(string id) => _window?.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
    private static AutomationElement WaitElement(string id) { AutomationElement? result = null; Wait(() => (result = Find(id)) is not null, id); return result!; }
    private static AutomationElement ByName(string name, ControlType? role = null)
    {
        AutomationElement? result = null;
        Wait(() => (result = _window!.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, role ?? ControlType.Button)))) is not null, name);
        return result!;
    }
    // The footer Grid has no control peer. Check its visible children, including progress during transitions.
    private static bool FooterHidden() => !Visible("operation-status") && !Visible("operation-progress")
        && !Visible("dismiss-status") && !Visible("cancel-operation");
    private static bool ResultVisible(string? expected = null) =>
        Find("operation-status") is { } status && !status.Current.IsOffscreen && status.Current.Name.Length > 0
        && (expected is null || status.Current.Name == expected) && Visible("dismiss-status");

    private static void Navigate(string page)
    {
        if (Find("page-" + page) is not null) return;
        if (page == "links") { Navigate("learning"); Invoke("learning-links"); WaitElement("page-links"); return; }
        var item = WaitElement("nav-" + page);
        if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern))
        {
            var selection = (SelectionItemPattern)pattern;
            if (selection.Current.IsSelected && page != "home")
            { Navigate("home"); item = WaitElement("nav-" + page); selection = (SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern); }
            selection.Select();
        }
        else Invoke(item);
        Wait(() => Find("page-" + page) is not null, page + " page");
    }
    private static void SetSearch(string query, string id = "link-search")
    {
        // The minute refresh can rebuild controls between consecutive inputs.
        var search = WaitElement(id);
        var edit = search.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)) ?? search;
        ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(query);
    }
    private static int TextColor(string id)
    {
        var text = (TextPattern)WaitElement(id).GetCurrentPattern(TextPattern.Pattern);
        return text.DocumentRange.GetAttributeValue(TextPattern.ForegroundColorAttribute) is int color
            ? color : throw new InvalidOperationException("The text provider did not report its rendered foreground color.");
    }
    private static void SelectMainColor(string color, string preferences)
    {
        Console.WriteLine($"Synthetic color selection: requested={color}");
        var combo = WaitElement("main-color");
        Wait(() => combo.Current.IsEnabled, "main color is enabled");
        if (combo.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();
        var expansion = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        Console.WriteLine($"Synthetic color popup before opening: {expansion.Current.ExpandCollapseState}");
        if (expansion.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expansion.Expand();
        AutomationElement? option = null;
        try
        {
            Wait(() => (option = _window!.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, UserPreferences.MainColorLabel(color)),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))))
                is { Current.IsEnabled: true, Current.IsOffscreen: false },
                "main color option is available");
        }
        catch (TimeoutException)
        {
            var current = Find("main-color");
            Console.Error.WriteLine("Synthetic color popup unresolved: "
                + (current is null ? "missing" : ((ExpandCollapsePattern)current
                    .GetCurrentPattern(ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState.ToString()));
            throw;
        }
        // Select once. UIA selection can leave the native popup open, obscuring
        // other controls; complete that interaction through the standard peer.
        ObserveMainColor("before-select", color, preferences, combo);
        ((SelectionItemPattern)option!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        var popup = expansion.Current.ExpandCollapseState;
        Console.WriteLine($"Synthetic color popup after one selection: {popup}");
        if (popup == ExpandCollapseState.Expanded) expansion.Collapse();
        ObserveMainColor("after-select", color, preferences, combo);
        try
        {
        Wait(() => SavedMainColor(preferences) == color
            && Find("main-color") is { } current && current.Current.IsEnabled
            && ((ExpandCollapsePattern)current.GetCurrentPattern(ExpandCollapsePattern.Pattern))
                .Current.ExpandCollapseState == ExpandCollapseState.Collapsed
            && ((SelectionPattern)current.GetCurrentPattern(SelectionPattern.Pattern)).Current
                .GetSelection() is [var selected] && selected.Current.Name == UserPreferences.MainColorLabel(color)
            && !_window!.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                .Cast<AutomationElement>().Any(item => !item.Current.IsOffscreen
                    && UserPreferences.MainColors.Any(key => item.Current.Name == UserPreferences.MainColorLabel(key))),
            "main color " + color + " is saved, displayed and its popup items are closed");
        }
        catch (TimeoutException)
        {
            ObserveMainColor("timeout", color, preferences, combo);
            throw;
        }
    }

    private static void ObserveMainColor(string phase, string color, string preferences, AutomationElement original)
    {
        if (Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE") != "1") return;
        try
        {
            var labels = UserPreferences.MainColors.Select(UserPreferences.MainColorLabel).ToHashSet();
            var current = Find("main-color");
            var stored = SavedMainColor(preferences);
            var selected = current is not null && current.TryGetCurrentPattern(SelectionPattern.Pattern, out var selection)
                ? ((SelectionPattern)selection).Current.GetSelection().Select(item => item.Current.Name)
                    .Select(name => labels.Contains(name) ? name : "unrecognized").ToArray() : [];
            var popup = current is not null && current.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expansion)
                ? ((ExpandCollapsePattern)expansion).Current.ExpandCollapseState.ToString() : "missing-or-unsupported";
            var visible = _window!.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                .Cast<AutomationElement>().Where(item => !item.Current.IsOffscreen)
                .Select(item => item.Current.Name).Where(labels.Contains).Distinct().Order().ToArray();
            Console.WriteLine($"Synthetic color state: phase={phase}; requested={color}; "
                + $"saved={(stored is null ? "missing" : UserPreferences.MainColors.Contains(stored) ? stored : "unrecognized")}; "
                + $"currentIsOriginal={current is not null && current.GetRuntimeId().SequenceEqual(original.GetRuntimeId())}; "
                + $"enabled={current?.Current.IsEnabled}; popup={popup}; "
                + $"selected=[{string.Join(",", selected)}]; visibleColors=[{string.Join(",", visible)}]");
        }
        catch (Exception error)
        {
            Console.WriteLine($"Synthetic color state: phase={phase}; observationUnavailable={error.GetType().Name}");
        }
    }

    private static string? SavedMainColor(string path)
    {
        if (!File.Exists(path)) return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.TryGetProperty("mainColor", out var color) ? color.GetString() : "default";
    }
    private static void PickMaterial(string? path) => PickFile("select-material-Exam", path);
    private static void PickFile(string buttonId, string? path)
    {
        var dialogs = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window), new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"));
        // The desktop picker is an owned window beneath the app in the UIA tree.
        // Restrict discovery to this app rather than unrelated desktop dialogs.
        var existing = _window!.FindAll(TreeScope.Descendants, dialogs).Cast<AutomationElement>().Select(e => e.Current.NativeWindowHandle).ToHashSet();
        AutomationElement? select = null;
        Wait(() => (select = Find(buttonId))?.Current.IsEnabled == true, "file selection is ready");
        if (select!.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        Invoke(select);
        var dialog = Read(() => _window!.FindAll(TreeScope.Descendants, dialogs).Cast<AutomationElement>()
            .FirstOrDefault(e => !existing.Contains(e.Current.NativeWindowHandle)), "native file picker opens");
        var handle = new PropertyCondition(AutomationElement.NativeWindowHandleProperty, dialog.Current.NativeWindowHandle);
        AutomationElement? PickerControl(ControlType type, string id) => dialog.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, type), new PropertyCondition(AutomationElement.AutomationIdProperty, id)));

        try
        {
            var button = Read(() => PickerControl(ControlType.Button, path is null ? "2" : "1"), "native file picker action");
            if (path is not null)
            {
                var edit = Read(() => PickerControl(ControlType.Edit, "1148"), "native file-name field");
                edit.SetFocus();
                Wait(() => edit.Current.HasKeyboardFocus, "native file-name field has focus");
                var name = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
                var fullPath = Path.GetFullPath(path);
                name.SetValue(fullPath);
                Wait(() => button.Current.IsEnabled && edit.Current.HasKeyboardFocus && name.Current.Value == fullPath,
                    "Open is ready with the full path in the focused file-name field");
            }
            else Wait(() => button.Current.IsEnabled, "Cancel is ready");
            ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            Wait(() => _window!.FindFirst(TreeScope.Descendants, handle) is null, "native file picker closes");
        }
        catch (TimeoutException error)
        {
            string? name = null, folder = null;
            try
            {
                if (PickerControl(ControlType.Edit, "1148")?.TryGetCurrentPattern(ValuePattern.Pattern, out var value) == true)
                    name = ((ValuePattern)value).Current.Value;
                // Include the address toolbar without matching a localized "Address" prefix.
                folder = string.Join(" | ", dialog.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolBar))
                    .Cast<AutomationElement>().Select(bar => bar.Current.Name).Where(text => text.Length > 0).DefaultIfEmpty("<unavailable>"));
            }
            catch (ElementNotAvailableException) { }
            throw new TimeoutException($"{error.Message} (file name='{name ?? "<unavailable>"}', folder/toolbars='{folder ?? "<unavailable>"}')", error);
        }
    }
    private static void PointerClick(AutomationElement element)
    {
        _lastStep = "pointer click on lesson text opens details";
        if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        element.SetFocus();
        if (!element.TryGetClickablePoint(out var point))
        {
            var bounds = element.Current.BoundingRectangle;
            if (element.Current.IsOffscreen || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidOperationException("The synthetic lesson is outside the visible viewport.");
            point = new System.Windows.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        }
        if (!SetCursorPos((int)point.X, (int)point.Y)) throw new InvalidOperationException("The test pointer could not be positioned.");
        MouseEvent(0x0002, 0, 0, 0, 0); MouseEvent(0x0004, 0, 0, 0, 0);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(uint action, uint parameter, out NativeRect value, uint update);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "mouse_event")] private static extern void MouseEvent(uint flags, uint x, uint y, uint data, nuint extra);
    private static void Invoke(string id)
    {
        // Find and invoke inside the retry boundary: a periodic render can
        // replace a control even between obtaining it and reading its ID.
        Wait(() =>
        {
            var current = Find(id);
            if (current?.Current.IsEnabled != true || !current.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)) return false;
            try { ((InvokePattern)pattern).Invoke(); return true; }
            catch (ElementNotEnabledException) { return false; }
        }, "invoke " + id);
    }
    private static void Invoke(AutomationElement element)
    {
        var id = element.Current.AutomationId; var name = element.Current.Name; var role = element.Current.ControlType;
        Wait(() =>
        {
            var current = id.Length > 0 ? Find(id) : _window!.FindFirst(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, role)));
            if (current?.Current.IsEnabled != true || !current.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)) return false;
            try { ((InvokePattern)pattern).Invoke(); return true; }
            catch (ElementNotEnabledException) { return false; }
        }, "invoke " + name);
    }
    private static void Toggle(AutomationElement element) => ((TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
    private static bool Checked(AutomationElement element) => ((TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On;
    private static string? SavedClass(string path)
    {
        if (!File.Exists(path)) return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var classes = document.RootElement.GetProperty("selectedClasses");
        return classes.GetArrayLength() == 1 ? classes[0].GetString() : null;
    }
    private static void Require(bool success, string label) { if (!success) throw new InvalidOperationException(label); _checks++; }
    private static void Wait(Func<bool> condition, string label)
    {
        _lastStep = label;
        var deadline = DateTime.UtcNow + Timeout;
        do
        {
            try { if (condition()) { _checks++; return; } }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(100);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException(label);
    }
}
