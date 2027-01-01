using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Notifications;

public static class WindowsNotice
{
    public static string Tag(string fingerprint) => fingerprint[..Math.Min(16, fingerprint.Length)];
    public static bool Allowed(bool registered, bool enabled) => registered && enabled;
}

public interface INotificationSink
{
    Task<bool> IsAllowedAsync(CancellationToken token);
    Task<bool> ContainsAsync(string kind, string fingerprint, CancellationToken token);
    Task<bool> ShowAsync(string kind, string fingerprint, int count, ScheduleNotice target, CancellationToken token);
    Task ClearAsync(CancellationToken token);
    Task ClearKindAsync(string kind, CancellationToken token);
}
public sealed class NotificationCoordinator(SchoolDataStore store, INotificationSink sink)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyDictionary<MaterialKind, string>? _localFiles;

    /// <summary>Before the first refresh, remember selections already on disk for upgrading older comparisons.</summary>
    public void RememberLocalFiles(IReadOnlyDictionary<MaterialKind, string> files) => _localFiles = files;

    /// <param name="international">Whether a row is only for international students; its own marking decides when this is null.</param>
    /// <param name="mappingRevision">Identifies the name rules behind <paramref name="international"/>.</param>
    public async Task CheckAsync(ScheduleData data, IReadOnlyDictionary<MaterialKind, string> acceptedDigests, UserPreferences preferences, DateOnly today, CancellationToken token = default, IReadOnlyDictionary<string, NotificationSourceState>? availability = null,
        Func<ScheduleChange, bool>? international = null, string mappingRevision = "no-mapping", bool registered = true,
        IReadOnlyDictionary<MaterialKind, string>? failedDigests = null)
    {
        static string Source(string key) => key.StartsWith("unreadable.", StringComparison.Ordinal) ? key["unreadable.".Length..] : key;
        static MaterialKind Material(string kind) => kind switch
        {
            "changes" => MaterialKind.Changes,
            "exam" => MaterialKind.Exam,
            _ => MaterialKind.ExamReturn
        };
        NotificationSourceState State(string kind) => availability?.GetValueOrDefault(kind) ?? (kind == "changes"
            ? data.Changes is null ? NotificationSourceState.Unavailable : NotificationSourceState.Available
            : acceptedDigests.ContainsKey(Material(kind)) ? NotificationSourceState.Available : NotificationSourceState.Unavailable);
        var visibility = new LessonVisibility(preferences);
        mappingRevision += visibility.ArtRevision;
        var selection = ScheduleNotice.SelectionRevision(preferences.SelectedClasses, preferences.International, mappingRevision);
        ScheduleNotice Notice(string kind, PendingNotice pending) => ScheduleNotice.Create(kind,
            acceptedDigests.GetValueOrDefault(Material(kind)) ?? failedDigests?.GetValueOrDefault(Material(kind)), selection,
            (pending.ChangeTargets ?? []).Select(target => SchoolDate.TryParse(target.Date, out var day) ? day : (DateOnly?)null).OfType<DateOnly>());
        await _gate.WaitAsync(token);
        try
        {
            var lease = await store.BeginAsync(token);
            NotificationBaseline saved; var damaged = false;
            // Without a readable baseline the accepted materials become the new one, as on the first import, and nothing is sent.
            try { saved = await store.ReadAsync<NotificationBaseline>(lease, "notifications", token) ?? new(); }
            catch (SchoolDataStore.InvalidPayloadException) { saved = new(); damaged = true; }
            // Older comparisons remember only readable files. A failed selection already on disk
            // is not a new update, even when its last successful analysis was for another file.
            if (saved.SeenFiles is null && _localFiles is { } local)
                saved = saved with { SeenFiles = new[] { "changes", "exam", "examReturn" }
                    .Where(kind => local.ContainsKey(Material(kind))).ToDictionary(kind => kind, kind => local[Material(kind)]) };
            // While registration is down, only advance the kinds the user muted.
            // Leaving enabled inputs out of Reconcile preserves their last comparison.
            var compareChanges = registered || !preferences.NotifyChanges;
            var compareSpecials = registered || !preferences.NotifySpecials;
            if (!compareChanges && !compareSpecials && State("changes") != NotificationSourceState.Absent
                && State("exam") != NotificationSourceState.Absent && State("examReturn") != NotificationSourceState.Absent) return;
            var specialDigests = acceptedDigests.Where(p => compareSpecials && (p.Key is MaterialKind.Exam or MaterialKind.ExamReturn))
                .ToDictionary(p => p.Key == MaterialKind.Exam ? "exam" : "examReturn", p => p.Value);
            var allowed = registered && await sink.IsAllowedAsync(token);
            var notifyChanges = allowed && preferences.NotifyChanges;
            var notifySpecials = allowed && preferences.NotifySpecials;
            var next = NotificationDiff.Reconcile(saved, !compareChanges || data.Changes is null ? null : NotificationDiff.Fingerprints(data.Changes, international, visibility), specialDigests,
                today, preferences.SelectedClasses.ToHashSet(), notifyChanges, notifySpecials, availability,
                data.PendingChanges is { Count: > 0 } unresolved ? new PendingChangeCoverage(unresolved) : null,
                acceptedDigests.TryGetValue(MaterialKind.Changes, out var changeDigest) ? new(changeDigest, Parsing.XlsxChangeReader.Version) : null,
                new(preferences.IncludesChanges, preferences.International, mappingRevision, visibility.ArtRevision), data.PersonalChanges);
            foreach (var kind in new[] { "changes", "exam", "examReturn" })
            {
                var material = Material(kind);
                if (!(kind == "changes" ? compareChanges : compareSpecials) && State(kind) != NotificationSourceState.Absent) continue;
                var digest = State(kind) == NotificationSourceState.Available ? acceptedDigests.GetValueOrDefault(material)
                    : failedDigests?.GetValueOrDefault(material);
                next = NotificationDiff.NoteUnreadable(saved, next, kind, State(kind), digest, data.PendingChanges,
                    preferences.SelectedClasses.ToHashSet(), today, kind == "changes" ? notifyChanges : notifySpecials);
            }
            if (!registered)
            {
                // Reconcile drops unsendable notices. Keep the original tags for enabled kinds.
                var pending = saved.Pending?.Where(pair => State(Source(pair.Key)) != NotificationSourceState.Absent
                    && (Source(pair.Key) == "changes" ? preferences.NotifyChanges : preferences.NotifySpecials))
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
                next = next with { Pending = pending };
            }
            if (damaged) await store.KeepDamagedAsync(lease, "notifications", token);
            await store.WriteAsync(lease, "notifications", next, token);
            _localFiles = null;
            if (!registered) return;
            // Windows can fail for one kind of notice; the other kinds are still handled, and the failure is reported at the end.
            Exception? failure = null;
            async Task Clear(string kind)
            {
                try
                {
                    await sink.ClearKindAsync(kind, token);
                    await sink.ClearKindAsync("unreadable." + kind, token);
                }
                catch (Exception error) when (error is not OperationCanceledException) { failure ??= error; }
            }
            // A material the user removed takes its notices with it.
            foreach (var kind in new[] { "changes", "exam", "examReturn" })
            {
                var removed = State(kind) == NotificationSourceState.Absent && (saved.SeenFiles?.ContainsKey(kind) == true
                    || saved.SpecialDigests?.ContainsKey(kind) == true || saved.Pending?.ContainsKey(kind) == true
                    || saved.Pending?.ContainsKey("unreadable." + kind) == true || kind == "changes" && saved.Source is not null);
                if (removed || !(kind == "changes" ? notifyChanges : notifySpecials)) await Clear(kind);
            }
            foreach (var pending in next.Pending ?? new Dictionary<string, PendingNotice>())
            {
                token.ThrowIfCancellationRequested();
                var source = Source(pending.Key);
                if (source == pending.Key && State(source) != NotificationSourceState.Available) continue;
                if (source != pending.Key && State(source) == NotificationSourceState.Unavailable &&
                    failedDigests?.GetValueOrDefault(Material(source)) != pending.Value.Fingerprint) continue;
                // Retry the same stable tag; reconcile accepted notifications before attempting another send.
                try
                {
                    if (!await sink.ContainsAsync(pending.Key, pending.Value.Fingerprint, token)
                        && !await sink.ShowAsync(pending.Key, pending.Value.Fingerprint, pending.Value.Count, Notice(source, pending.Value), token)) continue;
                }
                catch (Exception error) when (error is not OperationCanceledException) { failure ??= error; continue; }
                var remaining = new Dictionary<string, PendingNotice>(next.Pending!); remaining.Remove(pending.Key);
                // Once Windows accepted the notice, acknowledge it even if the user cancelled
                // during the OS call. The lease still rejects lock/retention invalidation.
                next = next with { Pending = remaining }; await store.WriteAsync(lease, "notifications", next, CancellationToken.None);
            }
            if (failure is not null) throw new InvalidOperationException("一部の通知を処理できませんでした。", failure);
        }
        finally { _gate.Release(); }
    }
    public Task ClearAsync(CancellationToken token = default) => sink.ClearAsync(token);
}
