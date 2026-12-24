using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

public sealed record UpdateResult(DataSet Kind, bool Updated, ApiFailure? Failure = null);
public sealed record RevisionCheckResult(
    IReadOnlyDictionary<DataSet, RevisionResult> Revisions,
    IReadOnlyDictionary<DataSet, ApiFailure> Failures)
{
    public static RevisionCheckResult Empty => new(new Dictionary<DataSet, RevisionResult>(), new Dictionary<DataSet, ApiFailure>());

    // A failed check must retain the last known update notice. A check of one
    // dataset must not clear failures or update notices belonging to another.
    public RevisionCheckResult Merge(RevisionCheckResult next)
    {
        var revisions = Revisions.ToDictionary();
        var failures = Failures.ToDictionary();
        foreach (var pair in next.Revisions) { revisions[pair.Key] = pair.Value; failures.Remove(pair.Key); }
        foreach (var pair in next.Failures) failures[pair.Key] = pair.Value;
        return new(revisions, failures);
    }
}

/// <summary>The last comparison of one saved data set with the distributed one. It describes only the saved version it names.</summary>
/// <param name="Latest">The distributed version of the last successful check.</param>
public sealed record SavedRevisionCheck(DataSet Kind, string Installed, string? Latest, DateTimeOffset? CheckedAt, ApiFailure? Failure)
{
    public bool Valid(DateTimeOffset now) => Enum.IsDefined(Kind) && ApiPayloads.ValidRevision(Installed) && (Latest is null) == (CheckedAt is null)
        && (Latest is null || ApiPayloads.ValidRevision(Latest)) && !(CheckedAt > now) && (Failure is { } failure ? Enum.IsDefined(failure) : Latest is not null);
}
public sealed record SavedRevisionChecks(IReadOnlyList<SavedRevisionCheck> Entries) { public const string Key = "api.checks"; }

/// <summary>Public checks never authenticate. A user-requested update authenticates once; each dataset commits independently.</summary>
public sealed class SharedDataUpdater(ApiClient api, SchoolDataStore store, TimeProvider? clock = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private sealed record LinksCheck(SchoolLease Lease, string? Installed, long Timestamp, long Generation);
    private LinksCheck? _linksCheck;
    private long _linksCheckGeneration;
    public void InvalidateLinksCheck()
    {
        Interlocked.Increment(ref _linksCheckGeneration);
        Volatile.Write(ref _linksCheck, null);
    }
    /// Even a cache hit must validate the retention marker and installed data.
    /// Returning a cached network result must never bypass the private lease.
    public async Task<bool> HasFreshLinksCheckAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            var installed = await InstalledAsync(DataSet.Links, lease, token);
            var cached = Volatile.Read(ref _linksCheck);
            return cached is not null && cached.Lease == lease && cached.Installed == installed &&
                cached.Generation == Interlocked.Read(ref _linksCheckGeneration) &&
                _clock.GetElapsedTime(cached.Timestamp) is var age && age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(5);
        }
        finally { _gate.Release(); }
    }
    public async Task<IReadOnlyDictionary<DataSet, RevisionResult>> CheckAsync(CancellationToken token = default)
        => (await CheckDetailedAsync(token)).Revisions;
    public Task<RevisionCheckResult> CheckDetailedAsync(CancellationToken token = default)
        => CheckDetailedAsync(Enum.GetValues<DataSet>(), token);
    public Task<RevisionCheckResult> CheckDetailedAsync(DataSet kind, CancellationToken token = default)
        => CheckDetailedAsync([kind], token);
    private async Task<RevisionCheckResult> CheckDetailedAsync(IEnumerable<DataSet> kinds, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            var results = new Dictionary<DataSet, RevisionResult>();
            var failures = new Dictionary<DataSet, ApiFailure>();
            var saved = (await LoadChecksAsync(lease, token)).ToDictionary(check => check.Kind);
            foreach (var kind in kinds)
            {
                var installed = await InstalledAsync(kind, lease, token);
                var prior = saved.GetValueOrDefault(kind); saved.Remove(kind);
                try
                {
                    var generation = Interlocked.Read(ref _linksCheckGeneration);
                    results[kind] = await api.CheckRevisionAsync(kind, installed, token);
                    if (installed is not null) saved[kind] = new(kind, installed, results[kind].Revision, _clock.GetUtcNow(), null);
                    if (kind == DataSet.Links && generation == Interlocked.Read(ref _linksCheckGeneration))
                        Volatile.Write(ref _linksCheck, new(lease, installed, _clock.GetTimestamp(), generation));
                }
                catch (ApiException error)
                {
                    failures[kind] = error.Failure;
                    if (installed is not null) saved[kind] = new(kind, installed, prior?.Latest, prior?.CheckedAt, error.Failure);
                }
            }
            try { await store.WriteAsync(lease, SavedRevisionChecks.Key, new SavedRevisionChecks([.. saved.Values.OrderBy(check => check.Kind)]), token); }
            catch (Exception error) when (!store.Damaged && error is InvalidDataException or IOException or UnauthorizedAccessException) { /* The answer itself is valid; only the note for the next start is lost. */ }
            return new(results, failures);
        }
        finally { _gate.Release(); }
    }
    /// <summary>The remembered checks that still describe the saved data. A damaged note is ignored; the next check replaces it.</summary>
    public async Task<IReadOnlyList<SavedRevisionCheck>> LoadChecksAsync(SchoolLease lease, CancellationToken token = default)
    {
        SavedRevisionChecks? saved;
        try { saved = await store.ReadAsync<SavedRevisionChecks>(lease, SavedRevisionChecks.Key, token); }
        catch (SchoolDataStore.InvalidPayloadException) { return []; }
        var now = _clock.GetUtcNow(); var current = new List<SavedRevisionCheck>();
        foreach (var check in saved?.Entries ?? [])
            if (check is not null && check.Valid(now) && current.All(other => other.Kind != check.Kind) && check.Installed == await InstalledAsync(check.Kind, lease, token)) current.Add(check);
        return current;
    }
    private async Task<string?> InstalledAsync(DataSet kind, SchoolLease lease, CancellationToken token) => kind switch
    {
        DataSet.Links => (await LoadLinksAsync(lease, token))?.Revision,
        DataSet.Mapping => (await LoadMappingAsync(lease, token))?.Revision,
        DataSet.Syllabus => (await LoadSyllabusAsync(lease, token))?.Revision,
        _ => (await LoadTimesAsync(lease, token))?.Revision
    };
    /// <summary>True when something is saved but cannot be used. It stays until a validated download replaces it.</summary>
    public async Task<bool> IsDamagedAsync(DataSet kind, SchoolLease lease, CancellationToken token = default) =>
        await store.ContainsAsync(lease, kind switch { DataSet.Links => "api.links", DataSet.Mapping => "api.mapping", DataSet.Syllabus => "api.syllabus", _ => "api.times" }, token)
            && await InstalledAsync(kind, lease, token) is null;
    public async Task<SavedLinks?> LoadLinksAsync(SchoolLease lease, CancellationToken token = default)
    {
        SavedLinks? saved;
        try { saved = await store.ReadAsync<SavedLinks>(lease, "api.links", token); }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
        if (saved is null || saved.Revision is null || !ApiPayloads.ValidRevision(saved.Revision)
            || saved.ApiETag is null || !ApiPayloads.ValidETag(saved.ApiETag) || saved.Payload is null) return null;
        try { _ = ApiPayloads.SavedLinks(saved.Payload); }
        catch (Exception error) when (error is ApiException or InvalidDataException or System.Text.Json.JsonException
            or InvalidOperationException or ArgumentException) { return null; }
        return saved;
    }
    public async Task<SavedMapping?> LoadMappingAsync(SchoolLease lease, CancellationToken token = default)
    {
        SavedMapping? saved;
        try { saved = await store.ReadAsync<SavedMapping>(lease, "api.mapping", token); }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
        if (saved is null) return null;
        if (saved.Revision is null || !ApiPayloads.ValidRevision(saved.Revision) || saved.Version is null
            || !System.Text.RegularExpressions.Regex.IsMatch(saved.Version, "^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")
            || saved.SchemaVersion is not (1 or 2) || saved.Rules is null
            || saved.ArchiveETag is null || !ApiPayloads.ValidETag(saved.ArchiveETag)
            || saved.ArchiveSha256 is null || !ApiPayloads.HexDigest(saved.ArchiveSha256)
            || !DateTimeOffset.TryParseExact(saved.PublishedAt, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out _)) return null;
        try { ApiPayloads.ValidateRules(saved.Rules, saved.SchemaVersion); }
        catch (ApiException) { return null; }
        return saved;
    }
    public async Task<SavedTimes?> LoadTimesAsync(SchoolLease lease, CancellationToken token = default)
    {
        SavedTimes? saved;
        try { saved = await store.ReadAsync<SavedTimes>(lease, "api.times", token); }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
        if (saved is null) return null;
        if (saved.Revision is null || !ApiPayloads.ValidRevision(saved.Revision) || saved.Data is null) return null;
        try { _ = saved.Data.Validated(); }
        catch (InvalidDataException) { return null; }
        return saved;
    }
    public async Task<SavedSyllabus?> LoadSyllabusAsync(SchoolLease lease, CancellationToken token = default)
    {
        SavedSyllabus? saved;
        try { saved = await store.ReadAsync<SavedSyllabus>(lease, "api.syllabus", token); }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
        if (saved is null || saved.Revision is null || !ApiPayloads.ValidRevision(saved.Revision) || saved.Data is null) return null;
        try { _ = saved.Data.Validated(); }
        catch (InvalidDataException) { return null; }
        return saved;
    }
    public async Task<IReadOnlyList<UpdateResult>> UpdateAsync(Func<CancellationToken, Task<string>> authenticate, CancellationToken token = default, IReadOnlyCollection<DataSet>? kinds = null)
    {
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            var revisions = new Dictionary<DataSet, string>();
            var results = new List<UpdateResult>();
            foreach (var kind in Enum.GetValues<DataSet>().Where(kind => kinds?.Contains(kind) != false))
            {
                try
                {
                    var revision = await api.CheckRevisionAsync(kind, await InstalledAsync(kind, lease, token), token);
                    if (revision.Changed) revisions[kind] = revision.Revision;
                    else results.Add(new(kind, false));
                }
                catch (ApiException error) { results.Add(new(kind, false, error.Failure)); }
            }
            if (revisions.Count == 0) return results;
            // The token is transient and is never passed to storage.
            var accessToken = await authenticate(token);
            foreach (var pair in revisions)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    switch (pair.Key)
                    {
                        case DataSet.Links: await store.WriteAsync(lease, "api.links", await api.DownloadLinksAsync(accessToken, pair.Value, token), token); break;
                        case DataSet.Mapping: await store.WriteAsync(lease, "api.mapping", await api.DownloadMappingAsync(accessToken, pair.Value, token), token); break;
                        case DataSet.Times: await store.WriteAsync(lease, "api.times", await api.DownloadTimesAsync(accessToken, pair.Value, token), token); break;
                        case DataSet.Syllabus: await store.WriteAsync(lease, "api.syllabus", await api.DownloadSyllabusAsync(accessToken, pair.Value, token), token); break;
                    }
                    results.Add(new(pair.Key, true));
                }
                catch (OperationCanceledException) { throw; }
                catch (ApiException error) { results.Add(new(pair.Key, false, error.Failure)); }
                catch { results.Add(new(pair.Key, false, ApiFailure.Storage)); }
            }
            return results;
        }
        finally { _gate.Release(); }
    }
}
