using System.Security.Cryptography;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Materials;

/// <summary>The selected workbook as it was opened for corrections. Saving is refused once the file or the saved corrections changed.</summary>
public sealed record ChangeEditorSession(ChangeWorkbookReview Review, string SourceIdentity, string Digest, string SourceName, int SchoolYear);

public sealed partial class MaterialCoordinator
{
    /// <summary>Corrections follow the selected path, so an updated file of the same name keeps them.</summary>
    private static string Identity(SourceRecord source) => source.Path;
    private static PersonalChangeSettings? Personal(SourceRecord source, int? year) =>
        source.Kind == MaterialKind.Changes && source.PersonalChanges is { } personal && personal.Year == year ? personal : null;

    private static ChangeWorkbookReview Review(SourceRecord source, byte[] bytes, int year, string? sheet, int? headerRow, CancellationToken token)
    {
        var personal = Personal(source, year);
        var view = XlsxChangeReader.ReadEditable(bytes, personal?.Layout, sheet, headerRow, personal?.ConfirmedLayoutDigest == source.Digest, token,
            checkProposal: personal is { ConfirmedLayoutDigest: null } && personal.ReviewedDigest == source.Digest);
        if (personal?.NeedsLayoutConfirmation == true) view = view with { RequiresLayoutConfirmation = true };
        return view.Restore(personal, Identity(source), source.Digest, year) with { Baseline = source.PersonalChanges };
    }

    /// <summary>Excluded rows saved by an earlier version become ordinary corrections. They are only valid for the file they were chosen in.</summary>
    private async Task<SourceRecord> ConvertRowSkipsAsync(SchoolLease lease, SourceRecord source, byte[]? bytes, CancellationToken token)
    {
        if (source.RowSkipConsent is not { } consent) return source;
        var converted = source.PersonalChanges;
        if (converted is null && consent.ValidFor(source, XlsxChangeReader.Version))
        {
            var original = bytes ?? await store.ReadOriginalAsync(lease, source.Id, token);
            try
            {
                converted = await Task.Run(() =>
                {
                    var view = XlsxChangeReader.ReadEditable(original, cancellationToken: token);
                    var rows = view.Table.Save(Identity(source), source.Digest, consent.SchoolYear, view.Table.LegacyExclusions(consent.Rows), token);
                    return rows is null ? null : new PersonalChangeSettings(consent.SchoolYear, view.Layout, rows, [],
                        view.RequiresLayoutConfirmation ? null : source.Digest, NeedsLayoutConfirmation: view.RequiresLayoutConfirmation);
                }, token);
            }
            // The rows can be chosen again; a choice that no longer fits its file must not stop the reading.
            catch (ChangeParseException) { }
            finally { if (bytes is null) CryptographicOperations.ZeroMemory(original); }
        }
        source = source with { RowSkipConsent = null, PersonalChanges = converted };
        await store.WriteAsync(lease, "selection." + source.Kind, source, token);
        return source;
    }

    /// <summary>Applies the saved corrections to a file. They are settled for this version even when a remaining question stops the result.</summary>
    private static async Task<(MaterialAnalysis, PersonalChangeSettings)> PrepareCorrectedAsync(SourceRecord source, byte[] bytes, int year, DateTimeOffset now,
        Action<PersonalChangeSettings> reconcile, MaterialAnalysis? previous, CancellationToken token)
    {
        var saved = Personal(source, year)!;
        var view = await ParseInBackground(() => Review(source, bytes, year, null, null, token), token);
        if (saved.ReviewedDigest != source.Digest)
        {
            var settled = view.Reconcile(saved, Identity(source), source.Digest, year);
            reconcile(settled);
        }
        if (view.RequiresLayoutConfirmation || view.Conflicts.Count > 0) throw new ChangeParseException(ChangeErrorCode.StaleConfirmation);
        var (analysis, personal) = await ParseInBackground(() => AnalyzeCorrected(source, view, view.Edits, year, now, previous, manual: false, token), token);
        // Nobody has seen this file yet, so it must not empty the schedule by itself.
        if (analysis.Changes!.Count == 0 && analysis.UnresolvedChanges is null && saved.ReviewedDigest != source.Digest)
            throw new ChangeParseException(ChangeErrorCode.StaleConfirmation);
        return (analysis, personal);
    }

    private static (MaterialAnalysis Analysis, PersonalChangeSettings Personal) AnalyzeCorrected(SourceRecord source, ChangeWorkbookReview view,
        IReadOnlyDictionary<int, ChangeRowEdit> edits, int year, DateTimeOffset now, MaterialAnalysis? previous, bool manual, CancellationToken token, IReadOnlyList<string>? previousHeaders = null)
    {
        var resolution = view.Table.Resolve(edits, year, token);
        var personal = new PersonalChangeSettings(year, view.Layout, view.Table.Save(Identity(source), source.Digest, year, edits, token), view.Previous, source.Digest,
            ConfirmedLayoutDigest: manual ? source.Digest : Personal(source, year)?.ConfirmedLayoutDigest);
        var evidence = manual || edits.Count > 0 || view.Edits.Count > 0 || previous?.NoticeEvidence is not null
            ? ChangeNoticeEvidence.Create(view.Table, edits, view.Edits, resolution.Records, previous?.ScheduleChanges ?? [], previous?.NoticeEvidence, year, token) : null;
        var withdrawals = ChangeWithdrawals.Create(view.Table, view.Edits, edits, resolution, manual, previous?.UndoneChanges ?? [], token, previousHeaders);
        return (Analysis(source, resolution, year, now, previous, withdrawals, personal: true, token) with { PersonalEdit = manual, NoticeEvidence = evidence, CorrectionKey = CorrectionKey(personal) }, personal);
    }

    internal Func<byte[], int, CancellationToken, ChangeResolution> ResolveChanges { get; init; } = XlsxChangeReader.Resolve;

    private MaterialAnalysis AnalyzeChanges(SourceRecord source, byte[] bytes, int year, DateTimeOffset now, MaterialAnalysis? previous, CancellationToken token) =>
        Analysis(source, ResolveChanges(bytes, year, token), year, now, previous,
            ChangeWithdrawals.None with { Fingerprints = previous?.UndoneChanges ?? [] }, personal: false, token);

    private static MaterialAnalysis Analysis(SourceRecord source, ChangeResolution resolution, int year, DateTimeOffset now,
        MaterialAnalysis? previous, ChangeWithdrawals withdrawals, bool personal, CancellationToken token)
    {
        var retained = ChangeRetention.Retain(resolution, source.Digest, Identity(source), personal, previous?.Changes is not { } rows ? null
            : new(new(previous.SourceDigest, previous.SourceName, previous.ParserVersion, previous.SchoolYear, previous.ParsedAt, previous.SourceModifiedAt), rows,
                previous.SourceIdentity, previous.Personal), previous?.RetainedChanges, withdrawals, token, XlsxChangeReader.Version);
        return new(source.Id, source.Kind, XlsxChangeReader.Version, source.Digest, source.OriginalName, now, year,
            Changes: resolution.Records, SourceModifiedAt: source.SourceModifiedAt,
            UnresolvedChanges: resolution.Unresolved.Count == 0 ? null : resolution.Unresolved, RetainedChanges: retained.Editions.Count == 0 ? null : retained.Editions)
        { SourceIdentity = Identity(source), Personal = personal, UndoneChanges = retained.Undone.Count == 0 ? null : retained.Undone };
    }

    private static string? CorrectionKey(PersonalChangeSettings? settings)
    {
        if (settings is null) return null;
        var bytes = DataCodec.Encode(settings);
        try { return NotificationDiff.Digest(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>Whether a result was made with the corrections that apply now.</summary>
    private static bool CorrectionsMatch(MaterialAnalysis analysis, SourceRecord source, int year) => source.RowSkipConsent is null
        && (Personal(source, year) is null ? !analysis.Personal : analysis.Personal && analysis.SourceIdentity == Identity(source)
            && analysis.CorrectionKey == CorrectionKey(Personal(source, year)));

    /// <param name="sheet">Another sheet than the confirmed or usual one.</param>
    /// <param name="headerRow">The one-based row that holds the column names.</param>
    public async Task<ChangeEditorSession> OpenChangeEditorAsync(int schoolYear, string? sheet = null, int? headerRow = null, CancellationToken token = default)
    {
        if (schoolYear is < 1900 or > 9998) throw new ChangeParseException(ChangeErrorCode.DefaultYear);
        await _gates[MaterialKind.Changes].WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            var source = await store.ReadAsync<SourceRecord>(lease, "selection.Changes", token) ?? throw new InvalidDataException("時間割変更のファイルが選ばれていません。");
            var bytes = await store.ReadOriginalAsync(lease, source.Id, token);
            try
            {
                source = await ConvertRowSkipsAsync(lease, source, bytes, token);
                var view = await Task.Run(() => Review(source, bytes, schoolYear, sheet, headerRow, token), token);
                if (await store.BeginAsync(token) != lease) throw new OperationCanceledException();
                return new(view, Identity(source), source.Digest, source.OriginalName, schoolYear);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { _gates[MaterialKind.Changes].Release(); }
    }

    /// <summary>Checks the selected file once more, then saves the corrections together with the result they give.</summary>
    /// <param name="view">The opened review, with the confirmed columns and settled conflicts.</param>
    public async Task SaveChangeEditsAsync(ChangeEditorSession session, ChangeWorkbookReview view, IReadOnlyDictionary<int, ChangeRowEdit> edits,
        int schoolYear, CancellationToken token = default)
    {
        // A local migration alone cannot prove that the file open in the editor is still the selected file.
        var check = await Run(MaterialKind.Changes, null, schoolYear, false, false, null, token, migrate: false);
        if (check.TimedOut || check.SaveFailed) throw new InvalidDataException(check.Error);
        await _gates[MaterialKind.Changes].WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            if ((await ReadCacheAsync<MaterialAttempt>(lease, "acquisition.Changes", token))?.Failure is { } failure) throw new InvalidDataException(failure);
            var source = await store.ReadAsync<SourceRecord>(lease, "selection.Changes", token);
            if (source is null || source.Digest != session.Digest || Identity(source) != session.SourceIdentity || schoolYear != session.SchoolYear
                || view.RequiresLayoutConfirmation || view.Conflicts.Count > 0 || source.PersonalChanges != session.Review.Baseline)
                throw new ChangeParseException(ChangeErrorCode.StaleConfirmation);
            var previous = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis.Changes", token);
            var active = edits.Where(pair => !pair.Value.IsEmpty).ToDictionary();
            var (analysis, personal) = await Task.Run(() => AnalyzeCorrected(source, view, active, schoolYear, _clock.GetUtcNow(), previous, manual: true, token, session.Review.Table.Headers), token);
            await store.SaveAnalysisAsync(lease, analysis, token, personal);
            await CollectOriginalsAsync(lease, token);
        }
        finally { _gates[MaterialKind.Changes].Release(); }
    }
}
