using System.Security.Cryptography;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Materials;

/// <summary>Reads a refused PDF with the recovery rules. Nothing is saved until the user has checked the whole result.</summary>
public sealed partial class MaterialCoordinator
{
    /// <summary>
    /// The present parser refused exactly this file at a place the recovery reads differently. Unreadable text, limits and
    /// embedded drawings are not among them: they would need character recognition.
    /// </summary>
    public static bool Recoverable(SourceRecord? source, MaterialAttempt? attempt) => source is not null && source.Kind != MaterialKind.Changes && attempt is not null
        && attempt.SourceDigest == source.Digest && attempt.ParserVersion == ParserVersion(source.Kind)
        && attempt.Failure is "P03" or "P04" or "P05" or "P06" or "P07" or "P08" or "P10" or "P13" or "P14" or "P15" or "P17" or "P18" or "P19" or "P20" or "P21";

    /// <param name="enabled">The user's setting, read again whenever it matters.</param>
    public async Task<RecoveryPreview> RecoverAsync(MaterialKind kind, Func<bool> enabled, CancellationToken token = default)
    {
        await _gates[kind].WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token); var source = await RecoverySourceAsync(lease, kind, enabled, token);
            var (document, result) = await WithOriginalAsync(lease, source, bytes => RecoveryRules.Read(bytes, kind, source.Digest, token), token);
            if (!RecoveryConversion.MatchesPeriod(document, lease.Period)) throw new RecoveryException(RecoveryCode.DifferentPeriod);
            return enabled() ? new(source.Id, kind, source.Digest, document, result) : throw new RecoveryException(RecoveryCode.Disabled);
        }
        finally { _gates[kind].Release(); }
    }
    /// <summary>Saves a preview as the analysis of the file it was read from, after proving that nothing changed meanwhile.</summary>
    public async Task AdoptAsync(RecoveryPreview preview, Func<bool> enabled, CancellationToken token = default)
    {
        await _gates[preview.Kind].WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token); var source = await RecoverySourceAsync(lease, preview.Kind, enabled, token);
            if (source.Id != preview.OriginalId || source.Digest != preview.SourceDigest || preview.Document.PdfHash != source.Digest) throw new RecoveryException(RecoveryCode.SourceChanged);
            if (!RecoveryConversion.MatchesPeriod(preview.Document, lease.Period)) throw new RecoveryException(RecoveryCode.DifferentPeriod);
            var now = _clock.GetUtcNow();
            var analysis = await WithOriginalAsync(lease, source, _ =>
            {
                if (RecoveryValidator.Validate(preview.Document, preview.Result, token).Count > 0) throw new RecoveryException(RecoveryCode.Unverified);
                return RecoveryConversion.Analysis(source, new(preview.Document, preview.Result, RecoveryValidator.Accept(preview.Document, preview.Result, now)));
            }, token);
            if (!enabled()) throw new RecoveryException(RecoveryCode.Disabled);
            try { await store.SaveAnalysisAsync(lease, analysis, token); }
            catch (Exception error) when (!store.Damaged && error is not OperationCanceledException) { throw new RecoveryException(RecoveryCode.NotSaved); }
            await CollectOriginalsAsync(lease, token);
        }
        finally { _gates[preview.Kind].Release(); }
    }
    private async Task<SourceRecord> RecoverySourceAsync(SchoolLease lease, MaterialKind kind, Func<bool> enabled, CancellationToken token)
    {
        if (!enabled()) throw new RecoveryException(RecoveryCode.Disabled);
        var source = await ReadCacheAsync<SourceRecord>(lease, "selection." + kind, token);
        return Recoverable(source, await ReadCacheAsync<MaterialAttempt>(lease, "attempt." + kind, token)) ? source! : throw new RecoveryException(RecoveryCode.NeedsAnalysis);
    }
    private async Task<T> WithOriginalAsync<T>(SchoolLease lease, SourceRecord source, Func<byte[], T> read, CancellationToken token)
    {
        byte[] bytes;
        try { bytes = await store.ReadOriginalAsync(lease, source.Id, token); }
        catch (Exception error) when (!store.Damaged && error is InvalidDataException or SchoolDataStore.InvalidPayloadException) { throw new RecoveryException(RecoveryCode.OriginalChanged); }
        try
        {
            if (NotificationDiff.Digest(bytes) != source.Digest) throw new RecoveryException(RecoveryCode.OriginalChanged);
            return await Task.Run(() =>
            {
                try { return read(bytes); }
                catch (PdfParseException error) { throw RecoveryException.From(error); }
                // An unforeseen shape of the file is a refusal, not a fault of the saved data.
                catch (Exception error) when (error is not (OperationCanceledException or RecoveryException or OutOfMemoryException)) { throw new RecoveryException(RecoveryCode.Unverified); }
            }, token);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    /// <summary>The adopted result for the same file while it still passes the present checks; otherwise null, and the file is parsed again.</summary>
    private static Task<MaterialAnalysis?> RenewAsync(MaterialAnalysis? saved, SourceRecord source, CancellationToken token) =>
        saved?.Recovery is null ? Task.FromResult<MaterialAnalysis?>(null) : Task.Run(() => RecoveryConversion.Renew(saved, source, token), token);
}
