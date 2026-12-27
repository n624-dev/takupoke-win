using System.Security.Cryptography;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Materials;

public sealed record MaterialResult(MaterialKind Kind, bool Changed, bool Parsed, string? Error = null, bool Reanalyzed = false, bool Transient = false, bool TimedOut = false, bool Replaced = false)
{
    public bool SaveFailed { get; init; }
}
public sealed partial class MaterialCoordinator(SchoolDataStore store, FileSourceReader reader, TimeProvider? timeProvider = null)
{
    private readonly Dictionary<MaterialKind, SemaphoreSlim> _gates = Enum.GetValues<MaterialKind>().ToDictionary(kind => kind, _ => new SemaphoreSlim(1, 1));
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public bool Reading(MaterialKind kind) => reader.Reading(kind);
    public event Action<MaterialKind>? ReadStateChanged { add => reader.ReadStateChanged += value; remove => reader.ReadStateChanged -= value; }
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    public Task<MaterialResult> SelectAsync(MaterialKind kind, string path, int schoolYear, CancellationToken token = default, Action<FileCheckStep>? step = null) => Run(kind, path, schoolYear, true, false, step, token);
    public Task<MaterialResult> RefreshAsync(MaterialKind kind, int schoolYear, CancellationToken token = default) => Run(kind, null, schoolYear, false, false, null, token);
    /// <param name="step">Called as the check moves on.</param>
    public Task<MaterialResult> CheckAsync(MaterialKind kind, int schoolYear, Action<FileCheckStep> step, CancellationToken token = default, string? expectedId = null) => Run(kind, null, schoolYear, false, false, step, token, expectedId);
    public Task<MaterialResult> ReparseAsync(MaterialKind kind, int schoolYear, CancellationToken token = default, Action<FileCheckStep>? step = null) => Run(kind, null, schoolYear, false, true, step, token);
    /// <summary>Forgets an optional material. It waits for a running read of the same file, which then finds no selection to update.</summary>
    public async Task RemoveAsync(MaterialKind kind, CancellationToken token = default)
    {
        if (kind is not (MaterialKind.Exam or MaterialKind.ExamReturn)) throw new ArgumentOutOfRangeException(nameof(kind));
        var requestedPeriod = store.CurrentPeriod;
        await _gates[kind].WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            if (lease.Period != requestedPeriod) throw new OperationCanceledException();
            await store.RemoveMaterialAsync(lease, kind, token);
            await CollectOriginalsAsync(lease, token);
        }
        finally { _gates[kind].Release(); }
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
    private async Task<MaterialResult> Run(MaterialKind kind, string? selectedPath, int year, bool selecting, bool reparsing, Action<FileCheckStep>? step, CancellationToken token, string? expectedId = null, bool migrate = true)
    {
        using var timeout = new CancellationTokenSource(ReadTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        try { return await RunCore(kind, selectedPath, year, selecting, reparsing, step, linked.Token, expectedId, migrate); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        { return new(kind, false, false, "ファイルの確認が時間切れになりました。", TimedOut: true); }
    }

    private async Task<MaterialResult> RunCore(MaterialKind kind, string? selectedPath, int year, bool selecting, bool reparsing,
        Action<FileCheckStep>? step, CancellationToken token, string? expectedId, bool migrate)
    {
        if (kind == MaterialKind.Changes && year is < 1900 or > 9998)
            return new(kind, false, false, new ChangeParseException(ChangeErrorCode.DefaultYear).Message);
        var requestedPeriod = store.CurrentPeriod;
        await _gates[kind].WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            if (lease.Period != requestedPeriod) throw new OperationCanceledException();
            SourceRecord? source; var damaged = false;
            try { source = await store.ReadAsync<SourceRecord>(lease, "selection." + kind, token); }
            catch (SchoolDataStore.InvalidPayloadException)
            {
                if (!selecting) return new(kind, false, false, DamagedSelection);
                source = null; damaged = true;
            }
            if (expectedId is not null && expectedId != source?.Id)
            {
                var latest = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis." + kind, token);
                return AnalysisMatches(latest, source, kind, year) ? new(kind, false, true, Replaced: true)
                    : new(kind, false, false, UnexpectedFailure);
            }
            if (!selecting && source is null) return new(kind, false, false);
            if (migrate && !selecting && !reparsing)
            {
                var saved = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis." + kind, token);
                var last = await ReadCacheAsync<MaterialAttempt>(lease, "attempt." + kind, token);
                if (NeedsMigration(source!, saved, last, year))
                {
                    // A provider may be offline indefinitely. Upgrade the local copy before asking it for a newer file.
                    byte[]? copy;
                    try { copy = await store.ReadOriginalAsync(lease, source!.Id, token); }
                    catch (Exception error) when (!store.Damaged && error is InvalidDataException or SchoolDataStore.InvalidPayloadException)
                    { copy = null; }
                    if (copy is not null)
                    {
                        try
                        {
                            if (NotificationDiff.Digest(copy) == source!.Digest)
                                return await ParseAsync(lease, source, copy, year, false, step, token);
                        }
                        finally { CryptographicOperations.ZeroMemory(copy); }
                    }
                }
            }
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
                    source = source with { LastCheckedAt = now };
                    var analysis = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis." + kind, token);
                    var version = ParserVersion(kind);
                    if (analysis?.SourceDigest == digest && analysis.ParserVersion == version
                        && (kind != MaterialKind.Changes || analysis.SchoolYear == year && CorrectionsMatch(analysis, source, year))
                        && (analysis.Recovery is null || await RenewAsync(analysis, source, token) is not null))
                    {
                        await store.SaveCheckAsync(lease, source, new(now, null, false, digest, year, ParserVersion: version), token);
                        return new(kind, false, true);
                    }
                    await store.SaveCheckAsync(lease, source, null, token);
                    var attempt = await ReadCacheAsync<MaterialAttempt>(lease, "attempt." + kind, token);
                    if (attempt?.SourceDigest == digest && attempt.Failure is not null && attempt.ParserVersion == version && (kind != MaterialKind.Changes || attempt.SchoolYear == year
                        && attempt.CorrectionKey == CorrectionKey(Personal(source, year))))
                        return new(kind, false, false, kind == MaterialKind.Changes || attempt.Failure == UnexpectedFailure ? attempt.Failure
                            : new PdfParseException(attempt.Failure, attempt.Page, attempt.Cell).Message);
                    return await ParseAsync(lease, source, content.Bytes, year, false, step, token);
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
                return await ParseAsync(lease, next, content.Bytes, year, true, step, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (SourceException failure)
            {
                await store.WriteAsync(lease, "acquisition." + kind, new MaterialAttempt(_clock.GetUtcNow(), failure.Message, false), token);
                return new(kind, false, false, failure.Message, Transient: failure.Transient);
            }
        }
        finally { _gates[kind].Release(); }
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
        var candidate = changed ? source : null;
        var original = changed ? bytes : null;
        async Task<MaterialResult> Save(MaterialAnalysis analysis, PersonalChangeSettings? personal)
        {
            step?.Invoke(FileCheckStep.Saving);
            try { await store.SaveAnalysisAsync(lease, analysis, token, personal, candidate, original); }
            catch (Exception error) when (!store.Damaged && (error is InvalidDataException || source.Kind != MaterialKind.Changes
                && error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException))
            {
                // The transaction rolled back. A failed write says nothing about
                // the input and must not suppress the next check of this digest.
                return new(source.Kind, false, false, ChangeParseException.MessageFor(ChangeErrorCode.Storage)) { SaveFailed = true };
            }
            await CollectOriginalsAsync(lease, token);
            return new(source.Kind, changed, true, Reanalyzed: !changed);
        }
        async Task<MaterialResult> Failed(MaterialAttempt attempt, string message)
        {
            step?.Invoke(FileCheckStep.Saving);
            await store.SaveFailureAsync(lease, source, original, attempt with { CorrectionKey = CorrectionKey(Personal(source, year)) }, token);
            await CollectOriginalsAsync(lease, token);
            return new(source.Kind, changed, false, message);
        }
        step?.Invoke(FileCheckStep.Parsing);
        try
        {
            var previous = await ReadCacheAsync<MaterialAnalysis>(lease, "analysis." + source.Kind, token);
            if (await RenewAsync(previous, source, token) is { } renewed)
                return await Save(renewed, null);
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
            PersonalChangeSettings? personal = null;
            MaterialAnalysis parsed;
            if (Personal(source, year) is not null)
                (parsed, personal) = await PrepareCorrectedAsync(source, bytes, year, now,
                    settled => source = source with { PersonalChanges = settled }, previous, token);
            else parsed = await ParseInBackground(Analyze, token);
            return await Save(parsed, personal);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnexpectedParseException)
        {
            return await Failed(new(now, UnexpectedFailure, true, source.Digest, year, ParserVersion: ParserVersion(source.Kind)), UnexpectedFailure);
        }
        catch (PdfParseException error)
        {
            return await Failed(new(now, error.Stage, true, source.Digest, year, ParserVersion: ParserVersion(source.Kind), Page: error.Page, Cell: error.Cell), error.Message);
        }
        catch (ChangeParseException error)
        {
            return await Failed(new(now, error.Message, true, source.Digest, year, error.Code, ParserVersion(source.Kind)), error.Message);
        }
    }
    public static bool NeedsMigration(SourceRecord source, MaterialAnalysis? saved, MaterialAttempt? last, int? year)
    {
        var version = ParserVersion(source.Kind);
        if (last?.SourceDigest == source.Digest && last.ParserVersion == version && last.Failure is not null
            && (source.Kind != MaterialKind.Changes || last.SchoolYear == year && last.CorrectionKey == CorrectionKey(Personal(source, year)))) return false;
        return saved?.SourceDigest == source.Digest ? saved.ParserVersion != version || saved.Recovery is { } adopted && adopted.Result.Metadata != RecoveryMetadata.Rules
            : last?.SourceDigest == source.Digest && last.ParserVersion != version;
    }

    public static bool AnalysisMatches(MaterialAnalysis? analysis, SourceRecord? source, MaterialKind kind, int? schoolYear) =>
        analysis is not null && source is not null && analysis.SourceDigest == source.Digest
        && analysis.ParserVersion == ParserVersion(kind) && (analysis.Recovery is null || analysis.Recovery.Result.Metadata == RecoveryMetadata.Rules)
        && (kind != MaterialKind.Changes || schoolYear is { } year && analysis.Changes is not null && analysis.SchoolYear == year && CorrectionsMatch(analysis, source, year));

    public static int ParserVersion(MaterialKind kind) => kind == MaterialKind.Changes ? XlsxChangeReader.Version
        : kind == MaterialKind.Timetable ? PdfScheduleParser.TimetableVersion : PdfScheduleParser.SpecialVersion;
}
