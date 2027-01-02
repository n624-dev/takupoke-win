using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

/// <summary>Whose syllabus was asked for. An answer for another target is never shown.</summary>
public sealed record DepartmentSyllabusTarget(string? DepartmentId, string? SampleDepartmentId, int SchoolYear)
{
    public static DepartmentSyllabusTarget From(SyllabusScope scope) => new(scope.DepartmentId, scope.SampleDepartmentId, scope.SchoolYear);
}
/// <summary>The last check of one target.</summary>
/// <param name="Distributed">The classes do not tell the department yet, but a syllabus of this school year is distributed.</param>
/// <param name="Updated">This check saved a newer syllabus.</param>
/// <param name="CheckedAt">When the saved syllabus was last confirmed to be the distributed one.</param>
public sealed record DepartmentSyllabusCheck(DepartmentSyllabusTarget Target, bool Distributed = false, bool Updated = false,
    DateTimeOffset? CheckedAt = null, ApiFailure? Failure = null);
/// <summary>The remembered check of the saved syllabus it names, for the next start.</summary>
public sealed record SavedDepartmentSyllabusCheck(string Installed, DateTimeOffset? CheckedAt = null, ApiFailure? Failure = null);

/// <summary>Keeps the syllabus of the one department in use, without authenticating. The saved data of another department stays until
/// the new one has arrived. Like all school data it is encrypted and deleted at the end of each half year.</summary>
public sealed class DepartmentSyllabusUpdater(ApiClient api, SchoolDataStore store, TimeProvider? clock = null)
{
    internal const string DataKey = "api.syllabus.department", CheckKey = "api.syllabus.department.check";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _state = new();
    private sealed record Attempt(DepartmentSyllabusTarget Target, SchoolDataPeriod Period, long Timestamp, int Seconds, long Generation);
    private Attempt? _last;
    private (DepartmentSyllabusTarget Target, CancellationTokenSource Cancellation)? _running;
    private sealed record Loading(SchoolLease Lease, long Generation);
    private Loading? _loaded;
    private long _generation;

    /// <summary>What is saved, of whichever department it is.</summary>
    public SyllabusLibrary? Library { get; private set; }
    /// <summary>Something is saved but cannot be used. It stays until a validated download replaces it.</summary>
    public bool Damaged { get; private set; }
    public DepartmentSyllabusCheck? LastCheck { get; private set; }

    /// <summary>The next check does not wait, and the saved data is read again.</summary>
    public void InvalidateChecks() => Interlocked.Increment(ref _generation);
    /// <summary>Forgets the data in memory. A request that is still running can no longer bring it back.</summary>
    public void Clear()
    {
        lock (_state)
        {
            Interlocked.Increment(ref _generation);
            Library = null; Damaged = false; LastCheck = null;
        }
    }
    private void Publish(long generation, Action change)
    {
        lock (_state)
        {
            if (generation != Interlocked.Read(ref _generation)) throw new OperationCanceledException();
            change();
        }
    }

    public bool Fresh(SyllabusScope scope) => _last is { } last && last.Target == DepartmentSyllabusTarget.From(scope)
        && last.Generation == Interlocked.Read(ref _generation) && last.Period == store.CurrentPeriod
        && _clock.GetElapsedTime(last.Timestamp).TotalSeconds is var age && age >= 0 && age < last.Seconds;

    public async Task LoadAsync(SchoolLease lease, CancellationToken token = default)
    {
        // Data that is already loaded does not wait for a request on the network.
        if (_loaded == new Loading(lease, Interlocked.Read(ref _generation))) return;
        await _gate.WaitAsync(token);
        try { await LoadSavedAsync(lease, Interlocked.Read(ref _generation), token); }
        finally { _gate.Release(); }
    }
    private async Task LoadSavedAsync(SchoolLease lease, long generation, CancellationToken token)
    {
        if (_loaded == new Loading(lease, generation)) return;
        SavedDepartmentSyllabus? saved = null; SavedDepartmentSyllabusCheck? check = null; var damaged = false;
        try
        {
            saved = await store.ReadAsync<SavedDepartmentSyllabus>(lease, DataKey, token);
            if (saved is not null && !ApiPayloads.ValidRevision(saved.Revision)) throw new InvalidDataException();
            saved?.Data.Validated();
        }
        catch (Exception error) when (error is SchoolDataStore.InvalidPayloadException or InvalidDataException) { saved = null; damaged = true; }
        try { check = await store.ReadAsync<SavedDepartmentSyllabusCheck>(lease, CheckKey, token); }
        catch (SchoolDataStore.InvalidPayloadException) { /* The next check replaces the note. */ }
        var restored = saved is not null && check is not null && check.Installed == saved.Revision && !(check.CheckedAt > _clock.GetUtcNow())
            && (check.Failure is not { } failure || Enum.IsDefined(failure)) ? check : null;
        Publish(generation, () =>
        {
            Library = saved is null ? null : new(saved); Damaged = damaged;
            if (restored is not null && LastCheck is null)
                LastCheck = new(new(saved!.Data.DepartmentId, saved.Data.DepartmentId, saved.Data.OpeningYear), CheckedAt: restored.CheckedAt, Failure: restored.Failure);
        });
        _loaded = new(lease, generation);
    }

    /// <summary>Checks the department in use and saves a newer syllabus of this school year. Automatic checks are left out for five minutes,
    /// or one minute after a failure, unless the department or school year has changed.</summary>
    /// <returns>Null when nothing was asked, or when a changed target replaced this check.</returns>
    public async Task<DepartmentSyllabusCheck?> RefreshAsync(Func<SyllabusScope> scope, bool force, CancellationToken token = default)
    {
        var requested = DepartmentSyllabusTarget.From(scope());
        lock (_state) { if (_running is { } running && running.Target != requested) running.Cancellation.Cancel(); }
        await _gate.WaitAsync(token);
        try
        {
            // The settings may have changed again during the wait.
            var current = scope(); var target = DepartmentSyllabusTarget.From(current);
            var lease = await store.BeginAsync(token);
            var generation = Interlocked.Read(ref _generation);
            if (!force && Fresh(current)) return null;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            lock (_state) _running = (target, request);
            try
            {
                var check = await CheckAsync(target, lease, generation, request.Token);
                request.Token.ThrowIfCancellationRequested();
                _last = new(target, lease.Period, _clock.GetTimestamp(), check.Failure is null ? 300 : 60, generation);
                // Without a department nothing was to be obtained, so there is no failure to show.
                if (target.DepartmentId is null) check = check with { Failure = null };
                Publish(generation, () => LastCheck = check);
                await RememberAsync(check, lease, request.Token);
                return check;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested && !token.IsCancellationRequested) { return null; }
            finally { lock (_state) _running = null; }
        }
        finally { _gate.Release(); }
    }

    private async Task<DepartmentSyllabusCheck> CheckAsync(DepartmentSyllabusTarget target, SchoolLease lease, long generation, CancellationToken token)
    {
        var result = LastCheck is { } last && last.Target == target ? last with { Updated = false, Failure = null } : new(target);
        try
        {
            if (target.DepartmentId is not { } department)
                return result with { Distributed = target.SampleDepartmentId is { } sample
                    && (await api.CheckDepartmentSyllabusAsync(sample, null, token))?.OpeningYear == target.SchoolYear };
            await LoadSavedAsync(lease, generation, token);
            var installed = Library is { } library && library.Belongs(department, target.SchoolYear) ? library.Saved.Revision : null;
            // The syllabus of another school year is not used, so its text is not obtained either.
            if (await api.CheckDepartmentSyllabusAsync(department, installed, token) is not { } revision || revision.OpeningYear != target.SchoolYear) return result;
            if (!revision.Result.Changed) return result with { CheckedAt = _clock.GetUtcNow() };
            // The distribution can change between the check and the body. Adopt the body's own revision.
            if (await api.DownloadDepartmentSyllabusAsync(department, target.SchoolYear, token) is not { } saved) return result;
            token.ThrowIfCancellationRequested();
            await store.WriteAsync(lease, DataKey, saved, token);
            Publish(generation, () => { Library = new(saved); Damaged = false; });
            return result with { Updated = true, CheckedAt = saved.FetchedAt };
        }
        catch (ApiException error) { return result with { Failure = error.Failure }; }
        catch (Exception error) when (!store.Damaged && error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        { return result with { Failure = ApiFailure.Storage }; }
    }

    private async Task RememberAsync(DepartmentSyllabusCheck check, SchoolLease lease, CancellationToken token)
    {
        if (Library is not { } library || !library.Belongs(check.Target.DepartmentId, check.Target.SchoolYear)) return;
        try { await store.WriteAsync(lease, CheckKey, new SavedDepartmentSyllabusCheck(library.Saved.Revision, check.CheckedAt, check.Failure), token); }
        catch (Exception error) when (!store.Damaged && error is InvalidDataException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { /* Only the note for the next start is lost. */ }
    }
}
