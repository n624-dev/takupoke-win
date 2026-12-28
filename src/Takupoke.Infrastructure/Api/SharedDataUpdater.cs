using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

public sealed record UpdateResult(DataSet Kind, bool Updated, ApiFailure? Failure = null);
public sealed record RevisionCheckResult(
    IReadOnlyDictionary<DataSet, RevisionResult> Revisions,
    IReadOnlyDictionary<DataSet, ApiFailure> Failures, bool? OutsideSchool = null)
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
        if (next.OutsideSchool == true) failures.Remove(DataSet.Campus);
        return new(revisions, failures, next.OutsideSchool ?? OutsideSchool);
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
    private sealed record Check(SchoolLease Lease, string? Installed, long Timestamp, int Seconds, long Generation);
    private readonly Dictionary<DataSet, Check> _checks = [];
    private long _generation;
    public void InvalidateChecks() => Interlocked.Increment(ref _generation);

    private bool Fresh(DataSet kind, SchoolLease lease, string? installed) =>
        _checks.TryGetValue(kind, out var entry) && entry.Lease == lease && entry.Installed == installed
        && entry.Generation == Interlocked.Read(ref _generation)
        && _clock.GetElapsedTime(entry.Timestamp).TotalSeconds is var age && age >= 0 && age < entry.Seconds;

    public async Task<bool> FreshAsync(IReadOnlyList<DataSet> kinds, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            foreach (var kind in kinds)
                if (!Fresh(kind, lease, await InstalledAsync(kind, lease, token))) return false;
            return true;
        }
        finally { _gate.Release(); }
    }

    private sealed record Outcome(DataSet Kind, string? Installed, RevisionResult? Result, ApiFailure? Failure);
    private async Task<Outcome?> RefreshOneAsync(DataSet kind, SchoolLease lease, bool force, CancellationToken token)
    {
        var installed = await InstalledAsync(kind, lease, token);
        var automatic = kind is DataSet.Links or DataSet.Campus or DataSet.Syllabus;
        if (automatic && !force && Fresh(kind, lease, installed)) return null;
        try
        {
            if (!automatic || installed is not null)
            {
                var check = await api.CheckRevisionAsync(kind, installed, token);
                if (!automatic || !check.Changed) return new(kind, installed, check, null);
            }
            // The distribution can change between the check and the body. Adopt the body's own revision.
            string revision;
            if (kind == DataSet.Syllabus)
            {
                var syllabus = await api.DownloadSyllabusAsync(token);
                await store.WriteAsync(lease, "api.syllabus", syllabus, token);
                revision = syllabus.Revision;
            }
            else
            {
                var links = await api.DownloadLinksAsync(kind, token);
                await store.WriteAsync(lease, LinkKey(kind), links, token);
                revision = links.Revision;
            }
            return new(kind, revision, new(revision, false, Downloaded: true), null);
        }
        catch (ApiException error) { return new(kind, installed, null, error.Failure); }
        catch (Exception error) when (!store.Damaged && error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        { return new(kind, installed, null, ApiFailure.Storage); }
    }

    public async Task<RevisionCheckResult> RefreshAsync(IReadOnlyList<DataSet> kinds, bool force, CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            var generation = Interlocked.Read(ref _generation);
            var results = new Dictionary<DataSet, RevisionResult>();
            var failures = new Dictionary<DataSet, ApiFailure>();
            bool? outside = null;
            var saved = (await LoadChecksAsync(lease, token)).ToDictionary(check => check.Kind);
            var outcomes = await Task.WhenAll(kinds.Select(kind => RefreshOneAsync(kind, lease, force, token)));
            token.ThrowIfCancellationRequested();
            foreach (var outcome in outcomes.OfType<Outcome>())
            {
                var (kind, installed, result, failure) = outcome;
                if (kind is DataSet.Links or DataSet.Campus or DataSet.Syllabus)
                    _checks[kind] = new(lease, installed, _clock.GetTimestamp(), failure is null ? 300 : 60, generation);
                if (kind == DataSet.Campus) outside = failure == ApiFailure.OutsideSchool;
                if (failure == ApiFailure.OutsideSchool)
                {
                    if (saved.TryGetValue(kind, out var previous) && previous.Failure is not null)
                    {
                        if (previous.Latest is null) saved.Remove(kind);
                        else saved[kind] = previous with { Failure = null };
                    }
                    continue;
                }
                saved.Remove(kind, out var prior);
                if (result is not null)
                {
                    results[kind] = result;
                    if (installed is not null) saved[kind] = new(kind, installed, result.Revision, _clock.GetUtcNow(), null);
                }
                else if (failure is { } error)
                {
                    failures[kind] = error;
                    if (installed is not null) saved[kind] = new(kind, installed, prior?.Latest, prior?.CheckedAt, error);
                }
            }
            try { await store.WriteAsync(lease, SavedRevisionChecks.Key, new SavedRevisionChecks([.. saved.Values.OrderBy(check => check.Kind)]), token); }
            catch (Exception error) when (!store.Damaged && error is InvalidDataException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { /* Only the note for the next start is lost. */ }
            return new(results, failures, outside);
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
        DataSet.Links or DataSet.Campus => (await LoadLinksAsync(lease, kind, token)) is { Payload.Version: "v2" } links ? links.Revision : null,
        DataSet.Mapping => (await LoadMappingAsync(lease, token))?.Revision,
        DataSet.Syllabus => (await LoadSyllabusAsync(lease, token))?.Revision,
        _ => (await LoadTimesAsync(lease, token))?.Revision
    };
    /// <summary>True when something is saved but cannot be used. It stays until a validated download replaces it.</summary>
    public async Task<bool> IsDamagedAsync(DataSet kind, SchoolLease lease, CancellationToken token = default)
    {
        if (kind is DataSet.Links or DataSet.Campus)
            return await store.ContainsAsync(lease, LinkKey(kind), token) && await LoadLinksAsync(lease, kind, token) is null;
        return await InstalledAsync(kind, lease, token) is null &&
            await store.ContainsAsync(lease, kind switch { DataSet.Mapping => "api.mapping", DataSet.Syllabus => "api.syllabus", _ => "api.times" }, token);
    }

    // The first validated campus response atomically replaces the old undivided list.
    private static string LinkKey(DataSet kind) => kind == DataSet.Campus ? "api.links" : "api.links.public";
    public async Task<SavedLinks?> LoadLinksAsync(SchoolLease lease, DataSet kind, CancellationToken token = default)
    {
        SavedLinks? saved;
        try { saved = await store.ReadAsync<SavedLinks>(lease, LinkKey(kind), token); }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
        if (saved?.Payload is null || saved.ApiETag is null || !ApiPayloads.ValidETag(saved.ApiETag)) return null;
        var legacy = kind == DataSet.Campus && saved.Payload.Version == "v1" && string.IsNullOrEmpty(saved.Payload.Access);
        if (!legacy && saved.Payload.Access != (kind == DataSet.Links ? "public" : "campus")) return null;
        if (!(legacy && string.IsNullOrEmpty(saved.Revision)) && !ApiPayloads.ValidRevision(saved.Revision)) return null;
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
        try
        {
            var saved = await store.ReadAsync<SavedSyllabus>(lease, "api.syllabus", token);
            if (saved?.Data is null) return null;
            if (saved.Data.SchemaVersion != 1)
            {
                if (!ApiPayloads.ValidRevision(saved.Revision)) return null;
                try { _ = saved.Data.Validated(); }
                catch (InvalidDataException) { return null; }
                return saved;
            }
        }
        catch (SchoolDataStore.InvalidPayloadException)
        {
            // A v1 subject without teachers cannot be decoded as a v2 subject.
        }
        // Inspect the stored version again before retiring anything. A damaged v2 stays in place.
        try { await store.RemoveOldSyllabusAsync(lease, token); }
        catch (SchoolDataStore.InvalidPayloadException) { }
        catch (Microsoft.Data.Sqlite.SqliteException) when (!store.Damaged) { }
        return null;
    }
    public async Task<IReadOnlyList<UpdateResult>> UpdateAsync(Func<CancellationToken, Task<string>> authenticate, CancellationToken token = default, IReadOnlyCollection<DataSet>? kinds = null)
    {
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            var revisions = new Dictionary<DataSet, string>();
            var results = new List<UpdateResult>();
            foreach (var kind in new[] { DataSet.Mapping, DataSet.Times }.Where(kind => kinds?.Contains(kind) != false))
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
                        case DataSet.Mapping: await store.WriteAsync(lease, "api.mapping", await api.DownloadMappingAsync(accessToken, pair.Value, token), token); break;
                        case DataSet.Times: await store.WriteAsync(lease, "api.times", await api.DownloadTimesAsync(accessToken, pair.Value, token), token); break;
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
