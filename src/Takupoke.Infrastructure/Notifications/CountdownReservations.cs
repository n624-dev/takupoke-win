using Takupoke.Core;

namespace Takupoke.Infrastructure.Notifications;

/// <summary>A notice held by Windows. The tag is <see cref="CountdownNotice.Tag"/>.</summary>
public readonly record struct CountdownReservation(string Tag, bool IsPrivate, bool LegacySchoolExam = false);

/// <summary>The Windows schedule and notification history of countdowns only.</summary>
public interface ICountdownScheduler
{
    bool IsAllowed();
    IReadOnlyList<CountdownReservation> Scheduled();
    IReadOnlyList<CountdownReservation> Delivered();
    void Add(CountdownNotice notice);
    void RemoveScheduled(CountdownReservation item);
    void RemoveDelivered(CountdownReservation item);
}

/// <summary>Makes the Windows schedule match the current plan. Windows itself is asked what is reserved, before and after.</summary>
public sealed class CountdownReservations(ICountdownScheduler scheduler, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string? _initialScope;
    private HashSet<string>? _initialReminders;

    /// <param name="holdPrivate">Keep class exam reservations as they are while class preferences cannot be read.</param>
    /// <returns>A message for each item that has notifications on, by target.</returns>
    public IReadOnlyDictionary<(Guid Id, string Target), string> Reconcile(IReadOnlyList<CountdownCard> cards, bool holdPrivate = false)
    {
        var wanted = cards.Where(card => card.Preferences.Notifications).ToArray();
        Dictionary<(Guid, string), string> Messages(Func<CountdownCard, string> text)
        {
            var result = new Dictionary<(Guid, string), string>();
            foreach (var card in wanted) result[(card.Id, card.TargetKey)] = text(card);
            return result;
        }
        try
        {
            var now = _clock.GetUtcNow();
            var automatic = wanted.FirstOrDefault(card => card.IsAutomatic);
            if (_initialReminders is null && !holdPrivate)
            {
                _initialScope = automatic?.ClassScope;
                _initialReminders = automatic?.Preferences.Reminders.Select(r => r.Key).ToHashSet() ?? [];
            }
            var allowed = scheduler.IsAllowed();
            var waiting = automatic is { Dates: null } && automatic.Availability.KeepsReservations();
            var planned = allowed ? CountdownNotice.Planned(wanted, now) : [];
            var keep = planned.Select(notice => new CountdownReservation(notice.Tag, notice.IsPrivate)).ToHashSet();
            bool Held(CountdownReservation item)
            {
                if (!allowed) return false;
                if (holdPrivate && item.IsPrivate) return true;
                if (!waiting || automatic is null || item.IsPrivate != (automatic.ClassScope is not null)) return false;
                if (!item.Tag.StartsWith('r')) return (item.IsPrivate || item.LegacySchoolExam) && automatic.ClassScope == _initialScope
                    && _initialReminders?.SetEquals(automatic.Preferences.Reminders.Select(r => r.Key)) == true;
                return automatic.Preferences.Reminders.Any(r => item.Tag.StartsWith(
                    CountdownNotice.AutomaticPrefix(automatic.ClassScope, r.Key), StringComparison.Ordinal));
            }
            foreach (var item in scheduler.Scheduled()) if (!keep.Contains(item) && !Held(item)) scheduler.RemoveScheduled(item);
            var current = scheduler.Scheduled().ToHashSet();
            foreach (var notice in planned)
            {
                if (holdPrivate && notice.IsPrivate) continue;
                if (current.Contains(new(notice.Tag, notice.IsPrivate)) || !notice.CanReserve(_clock.GetUtcNow())) continue;
                try { scheduler.Add(notice); }
                catch { /* The list read below decides what was reserved. */ }
            }
            // A notice already shown stays in the history while it still describes its item.
            var valid = allowed ? wanted.SelectMany(card => CountdownNotice.All(card, now)).Select(n => new CountdownReservation(n.Tag, n.IsPrivate)).ToHashSet() : [];
            try { foreach (var item in scheduler.Delivered()) if (!valid.Contains(item) && !Held(item)) scheduler.RemoveDelivered(item); }
            catch { /* The history can be unavailable although reservations are confirmed. */ }
            current = scheduler.Scheduled().ToHashSet();
            return Messages(card =>
            {
                if (!allowed) return Tr("Windowsでこのアプリの通知が許可されていません。");
                if (card.Availability == CountdownAvailability.Loading) return Tr("資料の読み込み後に予約を確認します。");
                if (card.Dates is null && current.Any(Held)) return Tr("前に予約した通知を残しています。");
                if (card.Dates is null || !card.Availability.UsesSavedDates()) return Tr("通知する日程がありません。");
                var expected = planned.Where(n => n.Id == card.Id && n.TargetKey == card.TargetKey).ToArray();
                if (expected.Length == 0) return Tr("これからの通知日時はありません。");
                var count = expected.Count(n => current.Contains(new(n.Tag, n.IsPrivate)));
                return count == expected.Length ? Trf($"{count}件予約済み") : Trf($"{count}件予約済み・{expected.Length - count}件を予約できません。");
            });
        }
        catch { return Messages(_ => Tr("通知の予約状況を確認できません。")); }
    }

    /// <summary>Withdraws every countdown notice, or only those made from school data. False when Windows could not be asked.</summary>
    public bool Clear(bool privateOnly = false)
    {
        try
        {
            foreach (var item in scheduler.Scheduled()) if (item.IsPrivate || !privateOnly) scheduler.RemoveScheduled(item);
            foreach (var item in scheduler.Delivered()) if (item.IsPrivate || !privateOnly) scheduler.RemoveDelivered(item);
            return !scheduler.Scheduled().Any(item => item.IsPrivate || !privateOnly);
        }
        catch { return false; }
    }
}
