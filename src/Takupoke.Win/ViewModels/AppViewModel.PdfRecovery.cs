using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Recovery;

namespace Takupoke.Win.ViewModels;

/// <summary>Recovery of a PDF the ordinary parser refused. It starts, and its result is used, only on the user's request.</summary>
public sealed partial class AppViewModel
{
    private RecoveryPreview? _pdfRecovery;
    private (MaterialKind Kind, string OriginalId, string Message)? _pdfRecoveryFailure;

    /// <summary>The selected file was refused by the present parser at a place the recovery reads differently.</summary>
    public bool CanRecoverPdf(MaterialKind kind) => Materials.GetValueOrDefault(kind) is { } snapshot && MaterialCoordinator.Recoverable(snapshot.Source, snapshot.ParseAttempt);
    /// <summary>The checked result waiting for the user, while the same file is selected and still refused.</summary>
    public RecoveryPreview? PdfRecovery(MaterialKind kind) => Preferences.RecoverPdfs && _pdfRecovery is { } preview && preview.Kind == kind
        && CanRecoverPdf(kind) && Materials[kind].Source!.Id == preview.OriginalId ? preview : null;
    /// <summary>Why the last recovery of the selected file ended without a result, or was not adopted.</summary>
    public string? PdfRecoveryFailure(MaterialKind kind) => _pdfRecoveryFailure is { } failure && failure.Kind == kind
        && Materials.GetValueOrDefault(kind)?.Source?.Id == failure.OriginalId ? Tr(failure.Message) : null;
    /// <summary>The result in use came from a recovery the user adopted.</summary>
    public bool UsesRecoveredPdf(MaterialKind kind) => HasCurrentAnalysis(kind) && Materials[kind].Analysis?.Recovery is not null;

    private void ClearPdfRecovery() { _pdfRecovery = null; _pdfRecoveryFailure = null; }

    internal TimeSpan RecoveryWait { get; set; } = TimeSpan.FromMinutes(3);
    public MaterialKind? SlowRecovery { get; private set; }
    private CancellationTokenSource? _recoveryStop;
    public void ContinueRecovery() => SlowRecovery = null;
    public void StopRecovery(MaterialKind kind)
    {
        if (SlowRecovery == kind) _recoveryStop?.Cancel();
    }

    private async Task WatchRecoveryAsync(MaterialKind kind, CancellationToken token)
    {
        try { await Task.Delay(RecoveryWait, token); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested) return;
        SlowRecovery = kind;
        SnapshotChanged?.Invoke();
    }

    public Task RecoverPdfAsync(MaterialKind kind) => RunAsync(token => RecoverStepAsync(kind, async () =>
    {
        ClearPdfRecovery();
        using var stop = _recoveryStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var watch = WatchRecoveryAsync(kind, stop.Token);
        try
        {
            var preview = await _materials.RecoverAsync(kind, () => Preferences.RecoverPdfs, stop.Token);
            stop.Token.ThrowIfCancellationRequested(); _pdfRecovery = preview;
        }
        finally
        {
            stop.Cancel();
            SlowRecovery = null; _recoveryStop = null;
            await watch;
        }
        Status = Tr("採用前に元のPDFと資料全体の内容を確認してください。");
    }), Tr("端末内で読み取り、原文を検証しています…"));

    /// <returns>Whether the whole result is now in use.</returns>
    public async Task<bool> AdoptPdfRecoveryAsync(RecoveryPreview preview)
    {
        var adopted = false;
        await RunAsync(token => RecoverStepAsync(preview.Kind, async () =>
        {
            _pdfRecoveryFailure = null;
            await _materials.AdoptAsync(preview, () => Preferences.RecoverPdfs, token);
            _pdfRecovery = null; await ReloadAsync(token); adopted = true;
            Status = Tr("復旧結果を採用しました。");
        }), Tr("元のPDFを再確認しています…"));
        return adopted;
    }
    private async Task RecoverStepAsync(MaterialKind kind, Func<Task> step)
    {
        var source = Materials.GetValueOrDefault(kind)?.Source?.Id ?? "";
        try { await step(); }
        catch (RecoveryException error)
        {
            // Only a failed save leaves the checked result worth trying again.
            if (error.Code != RecoveryCode.NotSaved) _pdfRecovery = null;
            _pdfRecoveryFailure = (kind, source, error.Message); Status = Tr(error.Message);
        }
    }
}
