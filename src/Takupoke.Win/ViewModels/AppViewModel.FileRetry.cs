using Takupoke.Core;
using Takupoke.Infrastructure.Materials;

namespace Takupoke.Win.ViewModels;

/// <summary>A file another program is still writing or syncing is read again shortly, without the user's help.</summary>
public sealed partial class AppViewModel
{
    private const int FileRetryLimit = 2;
    internal TimeSpan FileRetryDelay { get; set; } = TimeSpan.FromSeconds(3);
    /// <summary>Attempts already made after the last ordinary check, for the files still waiting for one.</summary>
    private readonly Dictionary<MaterialKind, int> _fileRetries = [];
    private CancellationTokenSource? _fileRetryStop;
    private Task _fileRetry = Task.CompletedTask;

    private void PlanFileRetry(MaterialResult result, int made = 0)
    {
        if (!result.Transient || made >= FileRetryLimit) { _fileRetries.Remove(result.Kind); return; }
        _fileRetries[result.Kind] = made;
        if (_fileRetryStop is not null || AutomaticRefreshPaused || Locked) return;
        var stop = _fileRetryStop = new(); _fileRetry = RetryFilesAsync(stop, PrivateEpoch, _operationGeneration);
    }
    private void StopFileRetry() { _fileRetries.Clear(); _fileRetryStop?.Cancel(); _fileRetryStop = null; }
    private async Task RetryFilesAsync(CancellationTokenSource stop, long epoch, long generation)
    {
        try
        {
            while (_fileRetries.Count > 0)
            {
                await Task.Delay(FileRetryDelay, stop.Token);
                if (Locked || AutomaticRefreshPaused || epoch != PrivateEpoch || generation != _operationGeneration) return;
                await RunAsync(async token =>
                {
                    // A check that ran while this one waited may have read the file already.
                    foreach (var (kind, made) in _fileRetries.ToArray())
                    {
                        if (Materials.GetValueOrDefault(kind)?.Source is null || kind == MaterialKind.Changes && AnalysisYear is null) { _fileRetries.Remove(kind); continue; }
                        PlanFileRetry(await _materials.RefreshAsync(kind, ParserYearFor(kind), token), made + 1);
                    }
                    await ReloadAsync(token);
                }, Tr("時間割ファイルの更新を確認しています。"), automatic: true);
                if (epoch != PrivateEpoch || generation != _operationGeneration) return;
            }
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(_fileRetryStop, stop)) _fileRetryStop = null; stop.Dispose(); }
    }
}
