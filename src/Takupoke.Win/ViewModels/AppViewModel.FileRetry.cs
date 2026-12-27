using Takupoke.Core;
using Takupoke.Infrastructure.Materials;

namespace Takupoke.Win.ViewModels;

/// <summary>A file another program is still writing or syncing is read again shortly, without the user's help.</summary>
public sealed partial class AppViewModel
{
    private const int FileRetryLimit = 2;
    internal TimeSpan FileRetryDelay { get; set; } = TimeSpan.FromSeconds(3);
    private async Task<MaterialResult> RefreshFileAsync(MaterialKind kind, CancellationToken token)
    {
        var id = Materials.GetValueOrDefault(kind)?.Source?.Id;
        var year = ParserYearFor(kind);
        var result = await TrackMaterialAsync(kind, step => _materials.CheckAsync(kind, year, step, token));
        for (var retry = 0; result.Transient && retry < FileRetryLimit && id is not null; retry++)
        {
            await Task.Delay(FileRetryDelay, token);
            if (_selections.ContainsKey(kind) || kind == MaterialKind.Changes && AnalysisYear != year) break;
            result = await TrackMaterialAsync(kind, step => _materials.CheckAsync(kind, year, step, token, id));
        }
        return result;
    }
}
