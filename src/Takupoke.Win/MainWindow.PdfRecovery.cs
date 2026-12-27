using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private const string PdfRecoveryPage = "recovery.";
    private string? _recoveryClass;

    private static string PdfRecoveryTitle(MaterialKind kind) => kind switch
    { MaterialKind.Timetable => Tr("時間割の復旧"), MaterialKind.Exam => Tr("試験時間割の復旧"), _ => Tr("試験返却時間割の復旧") };
    private static string PdfRecoveryNote => Tr("表の罫線と見出しからこのPC内だけで読み取り、外部へ送信しません。画像だけのPDFや、文字を取り出せないPDFには対応していません。");

    private Border PdfRecoverySetting()
    {
        var toggle = PreferenceControl(Switch(Tr("PDFの復旧を使用する"), _model.Preferences.RecoverPdfs));
        AutomationProperties.SetAutomationId(toggle, "use-pdf-recovery");
        BindPreferenceToggle(toggle, current => current.RecoverPdfs, (current, enabled) => current with { RecoverPdfs = enabled });
        return Card(Panel(toggle, SettingsDescription(PdfRecoveryNote)));
    }
    /// <summary>Offered beside the failed analysis of a PDF; a file that has no readable text or table only gets the reason.</summary>
    private void AddPdfRecoveryEntry(MaterialKind kind, string? failedStage)
    {
        if (_model.CanRecoverPdf(kind))
        {
            var entry = Panel(SettingsSectionTitle(Tr("復旧")), Text(Tr("新しい資料は未反映です。")));
            if (!_model.Preferences.RecoverPdfs) entry.Children.Add(SettingsDescription(Tr("設定の「PDFの復旧を使用する」をオンにすると、このPDFを別の方法で読み直せます。")));
            var open = Button(Tr("端末内で復旧する"), () => { _recoveryClass = null; return OpenPage(PdfRecoveryPage + kind); }, "recover-pdf-" + kind);
            open.IsEnabled = _model.Preferences.RecoverPdfs; entry.Children.Add(open); Add(Card(entry));
        }
        else if (failedStage is "P01" or "P02" or "P12" or "P24")
            Add(Card(Panel(SettingsSectionTitle(Tr("復旧")), SettingsDescription(Tr("このPDFは文字や表を取り出せないため、復旧できません。文字を選択できるPDFを学校の配布元から取得し直してください。")))));
    }
    private void BuildPdfRecovery(MaterialKind kind)
    {
        TitleText(PdfRecoveryTitle(kind), "page-recovery-" + kind);
        Add(IconButton(Tr("資料の詳細に戻る"), "back", () => OpenPage("material." + kind), "back-material"));
        Add(SettingsDescription(PdfRecoveryNote));
        var preview = _model.PdfRecovery(kind); var failure = _model.PdfRecoveryFailure(kind);
        if (failure is not null)
        {
            var warning = Text(failure); warning.Foreground = WarningBrush; AutomationProperties.SetAutomationId(warning, "pdf-recovery-failure"); Add(Card(warning));
        }
        if (preview is not null) { AddPdfRecoveryPreview(kind, preview); return; }
        if (_model.UsesRecoveredPdf(kind))
        {
            var adopted = Identified(Text(Tr("復旧結果を採用しました。")), "recovery-adopted");
            AutomationProperties.SetName(adopted, adopted.Text);
            Add(Card(Panel(InlineStatus(adopted), Button(Tr("解析結果を確認"), () => ShowAnalysis(kind), "recovered-analysis"))));
            return;
        }
        if (!_model.CanRecoverPdf(kind)) { Add(Card(SettingsDescription(Tr("復旧が必要な資料はありません。")))); return; }
        if (_model.SlowRecovery == kind)
        {
            Add(Card(Panel(Identified(Text(Tr("時間がかかっています。")), "recovery-taking-long"),
                Button(Tr("このまま続ける"), () => { _model.ContinueRecovery(); Render(); return Task.CompletedTask; }, "recovery-continue"),
                Button(Tr("中止"), () => { _model.StopRecovery(kind); return Task.CompletedTask; }, "recovery-stop"))));
        }
        var start = OperationButton(failure is null ? Tr("端末内で復旧を開始") : Tr("復旧を最初からやり直す"), () => _model.RecoverPdfAsync(kind), "start-pdf-recovery");
        start.IsEnabled &= _model.Preferences.RecoverPdfs;
        Add(Card(Panel(start, Button(Tr("元のPDFを確認"), () => OpenSavedPdf(kind, false), "recovery-source"))));
    }
    private void AddPdfRecoveryPreview(MaterialKind kind, RecoveryPreview preview)
    {
        var (document, result) = (preview.Document, preview.Result);
        var scope = Panel(SettingsSectionTitle(Tr("採用する資料全体")), DataField(Tr("年度"), Trf($"{document.SchoolYear}年度")));
        if (document.Term is { } term) scope.Children.Add(DataField(Tr("学期"), Tr(term)));
        scope.Children.Add(DataField(Localization.IsEnglish ? Tr("対象範囲") : Tr("対象"), Trf($"{document.Classes.Count}クラス・{document.Days.Count}日分")));
        scope.Children.Add(SettingsDescription(Tr("選択クラスだけでなく、以下の資料全体を採用します。元のPDFと読み取り結果を確認してください。")));
        scope.Children.Add(Button(Tr("元のPDFを確認"), () => OpenSavedPdf(kind, false), "recovery-source"));
        Add(Card(scope));

        var selected = _recoveryClass is { } chosen && document.Classes.Contains(chosen) ? chosen : document.Classes[0];
        var picker = new ComboBox { Header = Tr("クラス"), MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var name in document.Classes) picker.Items.Add(new ComboBoxItem { Content = ClassSelection.Display(name), Tag = name });
        picker.SelectedIndex = document.Classes.ToList().IndexOf(selected);
        AutomationProperties.SetAutomationId(picker, "recovery-class");
        var rows = Panel();
        void Show(string name) { rows.Children.Clear(); foreach (var row in RecoveryPreviewRow.Of(document, result, name)) rows.Children.Add(PdfRecoveryRow(row)); }
        picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is ComboBoxItem { Tag: string name }) { _recoveryClass = name; Show(name); } };
        Show(selected);
        Add(SettingsSectionTitle(Tr("読み取り結果"))); Add(Card(Panel(SettingInput(picker), rows)));

        var adopt = OperationControl(WrappingButton(Tr("この資料全体の結果を使用"), async () =>
        {
            if (await Dialog(Tr("この資料全体の結果を使用しますか？"), Text(Tr("採用前に元のPDFと資料全体の内容を確認してください。")), Tr("使用する"), Tr("キャンセル")) == ContentDialogResult.Primary)
                await _model.AdoptPdfRecoveryAsync(preview);
        }, "adopt-pdf-recovery"));
        adopt.Foreground = ActionBrush;
        Add(Card(Panel(adopt)));
    }
    private static StackPanel PdfRecoveryRow(RecoveryPreviewRow row)
    {
        var day = int.TryParse(row.Day, out var weekday) ? DateText.FullWeekday(weekday) : DateText.Full(row.Day);
        var periods = row.First == row.Last || Localization.IsEnglish ? PeriodCaption(row.First, row.Last)
            : Trf($"{string.Join(Tr("・"), Enumerable.Range(row.First, row.Last - row.First + 1))}限");
        var heading = Text(day + " · " + periods, 15);
        heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var panel = Panel(heading); panel.Spacing = 4;
        if (row.Lessons.Count == 0) panel.Children.Add(SettingsDescription(Tr("空欄")));
        foreach (var lesson in row.Lessons)
        {
            panel.Children.Add(Text(lesson.Subject));
            if (lesson.SavedClass is { } saved) panel.Children.Add(DataField(Tr("保存先クラス"), ClassSelection.Display(saved)));
            panel.Children.Add(SettingsDescription(Trf($"教員: {(lesson.Teacher.Length == 0 ? Tr("記載なし") : lesson.Teacher)} / 教室: {(lesson.Room.Length == 0 ? Tr("記載なし") : lesson.Room)}")));
        }
        if (row.Time is { } time) panel.Children.Add(SettingsDescription(time.Display));
        return panel;
    }
}
