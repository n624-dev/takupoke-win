using System.IO;
using System.Windows.Automation;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;
using Takupoke.Testing;
using Takupoke.Win.Platform;

namespace Takupoke.Win.UITests;

internal static partial class Program
{
    private static void CheckChangeCorrections(string executable, string root)
    {
        Stop();
        var workbook = PrepareChangeRowsAsync(root).GetAwaiter().GetResult();
        // Offline UI runs suppress automatic refresh. Run the same file check in the installed app.
        Start(executable);
        OpenSetting("materials");
        InvokeVisible("refresh-materials");
        WaitElement("file-check-result");
        Stop();
        VerifyUpgradedChangesAsync(root, workbook).GetAwaiter().GetResult();
        Start(executable);
        Wait(() => Find("home-material-warning-Changes")?.Current.Name.Contains("前回結果を表示") == true,
            "The retained result is stated without expanding file warnings");
        Capture("New-home-retained-changes");
        OpenChangeDetails();
        OpenChangeEditor();
        Require(!ByName("反映する").Current.IsEnabled, "Rows with an open question keep the corrections from being applied.");
        ExcludeRow(MismatchGroup, 3);
        // Closing with something entered asks first; discarding leaves everything as it was.
        Invoke(ByName("閉じる"));
        Invoke("change-discard");
        Wait(() => Find("change-pending-row-count") is null, "discarding closes the editor");
        Require(!ReadChangeStateAsync(root).GetAwaiter().GetResult(), "Discarded corrections leave the previous result and nothing saved.");

        OpenChangeEditor();
        Wait(() => WaitElement("change-pending-row-count").Current.Name.Contains("103行"), "Discarded choices are not silently restored.");
        ExcludeRow(MismatchGroup, 3);
        var layout = WaitElement("change-layout");
        ((ExpandCollapsePattern)layout.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
        InvokeVisible("change-use-header-row");
        ExcludeRow(SingleGroup, 4);
        Require(WaitElement("change-edited-rows").Current.Name.Contains("2行"), "Keeping the same header preserves both exclusions.");
        OpenGroup(TailGroup);
        Select("change-select-all");
        Require(Checked(WaitElement("change-select-row-200")), "Selecting all marks the listed rows.");
        InvokeVisible("change-group-exclude");
        Wait(() => Find("change-pending-row-count") is null && ByName("反映する").Current.IsEnabled, "every row is settled");
        InvokeVisible("change-preview");
        Wait(() => Find("change-preview-class") is not null && Shows("変更後") && Shows("架空科目A") && Shows("架空科目C"),
            "the preview shows both corrected subjects under the after label");
        Capture("New-change-preview");
        Invoke("change-editor-back");
        Wait(() => Find("change-preview-class") is null, "the preview closes");
        Require(!ReadChangeStateAsync(root).GetAwaiter().GetResult(), "Entering corrections alone does not save an analysis.");
        Invoke(ByName("反映する"));
        Wait(() => Shows("個人修正を反映しますか？"), "the Apply confirmation opens");
        Require(!ReadChangeStateAsync(root).GetAwaiter().GetResult(), "The last question appears before anything is saved.");
        DuringWrite(root, () => Invoke(ByName("反映する")), () =>
        {
            Wait(() => Shows("修正を保存しています。"), "the correction page reports the write in progress");
            Require(Find("change-editor-back") is null && !ByName("反映する").Current.IsEnabled,
                "the user cannot return to editing or submit again during the write");
            Require(!ReadChangeStateAsync(root).GetAwaiter().GetResult(), "the delayed write has not yet replaced the analysis");
        });
        Wait(() => Find("change-skipped-count")?.Current.Name.Contains("103行を除外中") == true, "The material details show the number of excluded rows.");
        Require(ReadChangeStateAsync(root).GetAwaiter().GetResult(), "The corrections were saved together with a result of only A and C.");

        Stop();
        Start(executable);
        OpenChangeDetails();
        Wait(() => Find("change-skipped-count")?.Current.Name.Contains("103行を除外中（3〜4行目、200〜300行目）") == true, "The corrections survive a restart.");
        Require(ReadChangeStateAsync(root).GetAwaiter().GetResult(), "Restart keeps the saved result and its corrections.");

        Invoke("edit-changes");
        Wait(() => Find("change-edited-rows") is not null && ByName("反映する").Current.IsEnabled, "the saved corrections are verified");
        InvokeVisible("change-all-rows"); InvokeVisible("change-editor-row-2");
        var field = "change-editor-field-6";
        EnterOnce(field, "架空科目D");
        Wait(() => ByName("反映する").Current.IsEnabled, "the replacement can be applied");
        Invoke(ByName("反映する"));
        Wait(() => Shows("個人修正を反映しますか？"), "the Apply confirmation opens");
        try
        {
            DuringWrite(root, () => Invoke(ByName("反映する")), () => File.Move(workbook, workbook + ".away"));
            WaitElement("change-review-operation-warning");
            Require(Shows("2行目") && IsEnabled(field)
                && ((ValuePattern)WaitElement(field).GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "架空科目D",
                "a missing original returns to the same editable row with the unsaved value");
            EnterOnce(field, "架空科目E");
            Invoke(ByName("閉じる")); Invoke("change-discard");
            Wait(() => Find("change-discard") is null, "the failed save can be discarded");
        }
        finally { if (File.Exists(workbook + ".away")) File.Move(workbook + ".away", workbook); }
    }

    private static async Task<string> PrepareChangeRowsAsync(string root)
    {
        var preferences = new PreferencesStore(root);
        await preferences.SaveAsync((await preferences.LoadAsync()) with { DefaultSchoolYear = "2032" });
        // Corrections follow the path of a file. A run on kept data starts without them only with another file.
        var path = Path.Combine(root, "fictional-change-rows-" + Guid.NewGuid().ToString("N") + ".xlsx");
        await File.WriteAllBytesAsync(path, FictionalChangeWorkbook.Valid());
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        var coordinator = new MaterialCoordinator(store, new(new WindowsFileIdentity()));
        Require((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed,
            "The actual file reader and parser accept the independent valid fixture.");
        var lease = await store.BeginAsync();
        var saved = (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
        await store.SaveAnalysisAsync(lease, saved with { ParserVersion = saved.ParserVersion - 1 });
        File.Delete(path);
        return path;
    }

    private static async Task VerifyUpgradedChangesAsync(string root, string path)
    {
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        var lease = await store.BeginAsync();
        var saved = (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
        Require(saved.ParserVersion == MaterialCoordinator.ParserVersion(MaterialKind.Changes) && !File.Exists(path)
            && saved.Changes!.Select(row => row.AfterSubject).SequenceEqual(new[] { "架空科目A", "架空科目C" }),
            "The installed app reads the previous version's saved workbook without the provider.");
        var coordinator = new MaterialCoordinator(store, new(new WindowsFileIdentity()));
        await File.WriteAllBytesAsync(path, FictionalChangeWorkbook.WithWeekdayTail());
        Require(!(await coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Parsed,
            "The updated invalid file retains the previous valid result.");
    }

    private static async Task<bool> ReadChangeStateAsync(string root)
    {
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        var lease = await store.BeginAsync();
        var source = (await store.ReadAsync<SourceRecord>(lease, "selection.Changes"))!;
        var analysis = (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
        Require(analysis.Changes!.Select(change => change.AfterSubject)
            .SequenceEqual(new[] { "架空科目A", "架空科目C" }),
            "The saved changes contain no rejected row B.");
        if (source.PersonalChanges?.Rows is not { } saved)
        {
            Require(analysis.OriginalId != source.Id && !analysis.Personal, "Without corrections the previous normal result is retained.");
            return false;
        }
        return saved.Entries.All(entry => entry.Edit.IsExclusionOnly)
            && saved.Entries.Select(entry => entry.Row).SequenceEqual(new[] { 3, 4 }.Concat(Enumerable.Range(200, 101)))
            && source.Id == analysis.OriginalId && analysis.Personal;
    }

    private static void OpenChangeDetails()
    {
        Navigate("settings");
        Invoke("settings-materials");
        Invoke("material-details-Changes");
        WaitElement("page-material-Changes");
    }

    private const string MismatchGroup = "change-group-WeekdayMismatch-3-3", SingleGroup = "change-group-WeekdayOnly-3-4", TailGroup = "change-group-WeekdayOnly-3-200";
    private static void OpenChangeEditor()
    {
        Invoke("edit-changes");
        WaitElement("change-pending-row-count");
    }

    private static void InvokeVisible(string id)
    {
        BringControlIntoView(WaitElement(id));
        Invoke(id);
    }
    private static void OpenGroup(string id)
    {
        InvokeVisible(id);
        WaitElement("change-select-all");
        Require(!WaitElement("change-group-exclude").Current.IsEnabled, "Excluding needs an explicit choice of rows.");
    }
    private static void ExcludeRow(string group, int row)
    {
        OpenGroup(group);
        Select("change-select-row-" + row);
        InvokeVisible("change-group-exclude");
        Wait(() => Find(group) is null && Find("change-select-all") is null, "the settled group leaves the overview");
    }
    private static void Select(string id)
    {
        var control = WaitElement(id);
        BringControlIntoView(control);
        control = WaitElement(id);
        Require(control.Current.IsEnabled && !Checked(control), "The actual checkbox starts unchecked.");
        // Toggles the native checkbox; it does not assign a stored choice.
        Toggle(control);
        Wait(() => Checked(WaitElement(id)), "one operation selects " + id);
    }

    private static System.Windows.Rect MeasuredDialogViewport(AutomationElement? scroller)
    {
        if (scroller is null) return System.Windows.Rect.Empty;
        // Use the nearest actual scrolling peer, not the outer ContentDialog
        // container which also includes the title and action area. Its bounds
        // were independently compared with the failed fictional screen capture.
        var bounds = scroller.Current.BoundingRectangle;
        if (bounds.IsEmpty) return System.Windows.Rect.Empty;
        return System.Windows.Rect.Intersect(bounds, _window!.Current.BoundingRectangle);
    }

    private static void BringControlIntoView(AutomationElement control)
    {
        var id = control.Current.AutomationId;
        if (control.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var item))
            ((ScrollItemPattern)item).ScrollIntoView();
        var scrolls = 0;
        System.Windows.Rect? previousBounds = null;
        AutomationElement? scroller = null;
        try
        {
            Wait(() =>
            {
                var current = Find(id);
                if (current is null) return false;
                var bounds = current.Current.BoundingRectangle;
                // Raw view includes native scroll peers omitted from the control view.
                var walker = TreeWalker.RawViewWalker;
                scroller = null; AutomationElement? resting = null;
                for (var parent = walker.GetParent(current); parent is not null; parent = walker.GetParent(parent))
                {
                    if (!parent.TryGetCurrentPattern(ScrollPattern.Pattern, out var candidate)) continue;
                    if (((ScrollPattern)candidate).Current.VerticallyScrollable) { scroller = parent; break; }
                    resting ??= parent;
                }
                // Contents that fit leave nothing to scroll; the control must then already be inside the resting view.
                if (scroller is null) return !bounds.IsEmpty && !current.Current.IsOffscreen && MeasuredDialogViewport(resting).Contains(bounds);
                var viewport = MeasuredDialogViewport(scroller);
                if (!bounds.IsEmpty && !viewport.IsEmpty && viewport.Contains(bounds)
                    && !current.Current.IsOffscreen) return true;
                if (bounds.IsEmpty || viewport.IsEmpty || scroller is null || scrolls >= 16) return false;
                // Observe layout movement before requesting another scroll.
                if (previousBounds == bounds) return false;
                previousBounds = bounds;
                var above = bounds.Top < viewport.Top;
                var distance = above ? viewport.Top - bounds.Top : bounds.Bottom - viewport.Bottom;
                var large = distance > viewport.Height / 2;
                var amount = above
                    ? large ? ScrollAmount.LargeDecrement : ScrollAmount.SmallDecrement
                    : large ? ScrollAmount.LargeIncrement : ScrollAmount.SmallIncrement;
                ((ScrollPattern)scroller.GetCurrentPattern(ScrollPattern.Pattern))
                    .Scroll(ScrollAmount.NoAmount, amount);
                scrolls++;
                return false;
            }, "reveal actual control " + id);
        }
        catch (TimeoutException)
        {
            if (Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE") == "1")
                Console.Error.WriteLine($"Synthetic control {id}: bounds={Find(id)?.Current.BoundingRectangle}, " +
                    $"offscreen={Find(id)?.Current.IsOffscreen}, scroller={scroller?.Current.ControlType}, " +
                    $"viewport={MeasuredDialogViewport(scroller)}, geometry={scroller?.Current.Name}, scrolls={scrolls}");
            var ancestor = Find(id);
            for (var depth = 0; ancestor is not null && depth < 12; depth++)
            {
                Console.Error.WriteLine($"Synthetic control ancestor: id={ancestor.Current.AutomationId}, " +
                    $"name={ancestor.Current.Name}, bounds={ancestor.Current.BoundingRectangle}");
                ancestor = TreeWalker.RawViewWalker.GetParent(ancestor);
                if (ancestor is not null && ancestor.GetRuntimeId().SequenceEqual(_window!.GetRuntimeId())) break;
            }
            Capture("change-control-unresolved");
            throw;
        }
    }
}
