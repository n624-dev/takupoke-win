using System.Security.Cryptography;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Materials;

public sealed record MaterialResult(MaterialKind Kind, bool Changed, bool Parsed, string? Error = null, bool Reanalyzed = false, bool Transient = false);
public sealed partial class MaterialCoordinator(SchoolDataStore store, FileSourceReader reader, TimeProvider? timeProvider = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    public Task<MaterialResult> SelectAsync(MaterialKind kind, string path, int schoolYear, CancellationToken token = default) => Run(kind, path, schoolYear, true, false, null, token);
    public Task<MaterialResult> RefreshAsync(MaterialKind kind, int schoolYear, CancellationToken token = default) => Run(kind, null, schoolYear, false, false, null, token);
    /// <param name="step">Called as the check moves on.</param>
    public Task<MaterialResult> CheckAsync(MaterialKind kind, int schoolYear, Action<FileCheckStep> step, CancellationToken token = default) => Run(kind, null, schoolYear, false, false, step, token);
    public Task<MaterialResult> ReparseAsync(MaterialKind kind, int schoolYear, CancellationToken token = default) => Run(kind, null, schoolYear, false, true, null, token);
    /// <summary>Forgets an optional material. It waits for a running read of the same file, which then finds no selection to update.</summary>
    public async Task RemoveAsync(MaterialKind kind, CancellationToken token = default)
    {
        if (kind is not (MaterialKind.Exam or MaterialKind.ExamReturn)) throw new ArgumentOutOfRangeException(nameof(kind));
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            await store.RemoveMaterialAsync(lease, kind, token);
            await CollectOriginalsAsync(lease, token);
        }
        finally { _gate.Release(); }
    }
    private const string DamagedSelection = "選んだ資料の保存情報を読み込めません。資料を選び直してください。";
    private const string DamagedOriginal = "保存した原本を読み込めません。元のファイルを選び直してください。";
    private const string UnexpectedFailure = "資料を解析できませんでした。正常な解析結果は保持しています。";
    /// <summary>The parser or its result failed in a way it does not describe itself.</summary>
    private sealed class UnexpectedParseException(Exception inner) : Exception(UnexpectedFailure, inner);
    /// <summary>An unreadable result or attempt is only a cache: it counts as missing and is made again from the material.</summary>
    private async Task<T?> ReadCacheAsync<T>(SchoolLease lease, string key, CancellationToken token) where T : class
    {
        try { return await store.ReadAsync<T>(lease, key, token); }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
    }
    /// <summary>Unused originals can be removed later; that must not turn a saved result into a failure.</summary>
    private async Task CollectOriginalsAsync(SchoolLease lease, CancellationToken token)
    {
        try { await store.CollectOriginalsAsync(lease, token); }
        catch (Exception error) when (error is not OperationCanceledException) { }
    }
    private async Task<MaterialResult> Run(MaterialKind kind, string? selectedPath, int year, bool selecting, bool reparsing, Action<FileCheckStep>? step, CancellationToken token)
    {
        if (kind == MaterialKind.Changes && year is < 1900 or > 9998)
            return new(kind, false, false, new ChangeParseException(ChangeErrorCode.DefaultYear).Message);
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            SourceRecord? source; var damaged = false;
            try { source = await store.ReadAsync<SourceRecord>(lease, "selection." + kind, token); }
            catch (SchoolDataStore.InvalidPayloadException)
            {
                if (!selecting) return new(kind, false, false, DamagedSelection);
                source = null; damaged = true;
            }
            if (!selecting && source is null) return new(kind, false, false);
            if (reparsing)
            {
                byte[] bytes;
                try { bytes = await store.ReadOriginalAsync(lease, source!.Id, token); }
                catch (Exception error) when (!store.Damaged && error is InvalidDataException or SchoolDataStore.InvalidPayloadException)
                { return new(kind, false, false, DamagedOriginal); }
                try { return await ParseAsync(lease, source, bytes, year, false, step, token); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            try
            {
                // The selection follows this exact path. Atomic saves and sync can
                // replace its file ID between acquisitions. The reader still proves
                // that the current handle and path stay identical during this read.
                step?.Invoke(FileCheckStep.Acquiring);
                using var content = await reader.ReadAsync(selectedPath ?? source!.Path, kind,
                    expectedIdentity: null, token);
                step?.Invoke(FileCheckStep.CheckingDigest);
                var digest = NotificationDiff.Digest(content.Bytes); var now = _clock.GetUtcNow();
                if (!selecting && digest == source!.Digest)
                {
                    source = source with { FileIdentity = content.Identity, SourceModifiedAt = content.ModifiedAt };
                    source = await ConvertRowSkipsAsync(lease, source, content.Bytes, token);
                    await store.WriteAsync(lease, "selection." + kind, source with { LastCheckedAt = now }, token);
                    await store.WriteAsync(lease, "acquisition." + kind, new MaterialAttempt(now, null, false, digest), token);
                    var analysis = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis." + kind, token);
                    var attempt = await ReadCacheAsync<MaterialAttempt>(lease, "attempt." + kind, token);
                    var version = ParserVersion(kind);
                    if (analysis?.SourceDigest == digest && analysis.ParserVersion == version
                        && (kind != MaterialKind.Changes || analysis.SchoolYear == year && CorrectionsMatch(analysis, source, year))
                        && (analysis.Recovery is null || await RenewAsync(analysis, source, token) is not null))
                    {
                        await store.WriteAsync(lease, "attempt." + kind,
                            new MaterialAttempt(now, null, false, digest, year, ParserVersion: version), token);
                        return new(kind, false, true);
                    }
                    if (attempt?.SourceDigest == digest && attempt.Failure is not null && attempt.ParserVersion == version && (kind != MaterialKind.Changes || attempt.SchoolYear == year))
                        return new(kind, false, false, kind == MaterialKind.Changes || attempt.Failure == UnexpectedFailure ? attempt.Failure
                            : new PdfParseException(attempt.Failure, attempt.Page, attempt.Cell).Message);
                    return await ParseAsync(lease, source with { LastCheckedAt = now }, content.Bytes, year, false, step, token);
                }
                var target = Path.GetFullPath(selectedPath ?? source!.Path);
                PersonalChangeSettings? corrections = null;
                if (kind == MaterialKind.Changes && source is not null && string.Equals(source.Path, target, StringComparison.OrdinalIgnoreCase))
                {
                    // The earlier original is still needed to describe the rows excluded in it.
                    try { corrections = (await ConvertRowSkipsAsync(lease, source, null, token)).PersonalChanges; }
                    catch (Exception error) when (!store.Damaged && error is InvalidDataException or SchoolDataStore.InvalidPayloadException) { corrections = source.PersonalChanges; }
                    target = source.Path;
                }
                var next = new SourceRecord(Guid.NewGuid().ToString("N"), kind, target, content.Identity,
                    Path.GetFileName(selectedPath ?? source!.Path), digest, content.Bytes.Length, now, now, content.ModifiedAt, PersonalChanges: corrections);
                if (damaged) await store.KeepDamagedAsync(lease, "selection." + kind, token);
                await store.SaveOriginalAsync(lease, next, content.Bytes, token);
                await store.WriteAsync(lease, "acquisition." + kind, new MaterialAttempt(now, null, false, digest), token);
                return await ParseAsync(lease, next, content.Bytes, year, true, step, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (SourceException failure)
            {
                await store.WriteAsync(lease, "acquisition." + kind, new MaterialAttempt(_clock.GetUtcNow(), failure.Message, false), token);
                return new(kind, false, false, failure.Message, Transient: failure.Transient);
            }
        }
        finally { _gate.Release(); }
    }
    private static Task<T> ParseInBackground<T>(Func<T> parse, CancellationToken token) => Task.Run(() =>
    {
        try { return parse(); }
        catch (Exception error) when (error is not (OperationCanceledException or PdfParseException or ChangeParseException or OutOfMemoryException))
        { throw new UnexpectedParseException(error); }
    }, token);
    private async Task<MaterialResult> ParseAsync(SchoolLease lease, SourceRecord source, byte[] bytes, int year, bool changed, Action<FileCheckStep>? step, CancellationToken token)
    {
        if (source.Kind == MaterialKind.Changes) source = await ConvertRowSkipsAsync(lease, source, bytes, token);
        var now = _clock.GetUtcNow();
        step?.Invoke(FileCheckStep.Parsing);
        try
        {
            var previous = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis." + source.Kind, token);
            if (await RenewAsync(previous, source, token) is { } renewed)
            {
                step?.Invoke(FileCheckStep.Saving);
                await store.SaveAnalysisAsync(lease, renewed, token);
                await CollectOriginalsAsync(lease, token);
                return new(source.Kind, changed, true, Reanalyzed: !changed);
            }
            MaterialAnalysis Analyze()
            {
                token.ThrowIfCancellationRequested();
                if (source.Kind == MaterialKind.Changes) return AnalyzeChanges(source, bytes, year, now, previous, token);
                var pages = PdfPigLayoutReader.Read(bytes, source.Kind, token);
                if (source.Kind == MaterialKind.Timetable)
                {
                    var timetable = PdfScheduleParser.Timetable(pages, token);
                    return new MaterialAnalysis(source.Id, source.Kind, PdfScheduleParser.TimetableVersion, source.Digest, source.OriginalName, now, timetable.SchoolYear, Timetable: timetable);
                }
                var special = PdfScheduleParser.Special(pages, source.Kind, token);
                return new MaterialAnalysis(source.Id, source.Kind, PdfScheduleParser.SpecialVersion, source.Digest, source.OriginalName, now, special.SchoolYear, Special: special);
            }
            if (Personal(source, year) is not null)
            {
                await SaveCorrectedAsync(lease, source, bytes, year, now, step, previous, token);
                await CollectOriginalsAsync(lease, token);
                return new(source.Kind, changed, true, Reanalyzed: !changed);
            }
            var parsed = await ParseInBackground(Analyze, token);
            step?.Invoke(FileCheckStep.Saving);
            try { await store.SaveAnalysisAsync(lease, parsed, token); }
            catch (InvalidDataException error) when (!store.Damaged) { throw new UnexpectedParseException(error); }
            await CollectOriginalsAsync(lease, token);
            return new(source.Kind, changed, true, Reanalyzed: !changed);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnexpectedParseException) { return await SaveUnexpectedAsync(lease, source, now, year, changed, token); }
        catch (PdfParseException error)
        {
            await store.WriteAsync(lease, "attempt." + source.Kind, new MaterialAttempt(now, error.Stage, true, source.Digest, year, ParserVersion: ParserVersion(source.Kind), Page: error.Page, Cell: error.Cell), token);
            await CollectOriginalsAsync(lease, token);
            return new(source.Kind, changed, false, error.Message);
        }
        catch (ChangeParseException error)
        {
            await store.WriteAsync(lease, "attempt." + source.Kind, new MaterialAttempt(now, error.Message, true, source.Digest, year, error.Code, ParserVersion(source.Kind)), token);
            await CollectOriginalsAsync(lease, token);
            return new(source.Kind, changed, false, error.Message);
        }
    }
    private async Task<MaterialResult> SaveUnexpectedAsync(SchoolLease lease, SourceRecord source, DateTimeOffset at, int year, bool changed, CancellationToken token)
    {
        await store.WriteAsync(lease, "attempt." + source.Kind, new MaterialAttempt(at, UnexpectedFailure, true, source.Digest, year, ParserVersion: ParserVersion(source.Kind)), token);
        await CollectOriginalsAsync(lease, token);
        return new(source.Kind, changed, false, UnexpectedFailure);
    }
    public static bool AnalysisMatches(MaterialAnalysis? analysis, SourceRecord? source, MaterialKind kind, int? schoolYear) =>
        analysis is not null && source is not null && analysis.SourceDigest == source.Digest
        && analysis.ParserVersion == ParserVersion(kind) && (analysis.Recovery is null || analysis.Recovery.Result.Metadata == RecoveryMetadata.Rules)
        && (kind != MaterialKind.Changes || schoolYear is { } year && analysis.Changes is not null && analysis.SchoolYear == year && CorrectionsMatch(analysis, source, year));

    public static int ParserVersion(MaterialKind kind) => kind == MaterialKind.Changes ? XlsxChangeReader.Version
        : kind == MaterialKind.Timetable ? PdfScheduleParser.TimetableVersion : PdfScheduleParser.SpecialVersion;
}
