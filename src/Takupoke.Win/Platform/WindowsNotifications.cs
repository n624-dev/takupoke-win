using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Takupoke.Core;
using Takupoke.Infrastructure.Notifications;

namespace Takupoke.Win.Platform;

public sealed class WindowsNotifications(TimeProvider? clock = null) : INotificationSink, IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private bool _disposed;
    private long? _failedAt;
    public bool RegistrationPending { get { lock (_gate) return !_disposed && _failedAt.HasValue; } }
    public bool IsRegistered => _registered;
    private volatile bool _registered;
    public event Action<ScheduleNotice?>? Activated;
    private string _status = Key("通知の利用状態を確認していません。");
    private enum DeliveryState { None, Sent, Failed }
    private DeliveryState _delivery;
    private string DeliveryMessage => _delivery switch
    {
        DeliveryState.Sent => Tr("\nWindows通知を送信しました。"),
        DeliveryState.Failed => Tr("\n通知を送信できませんでした。Windowsの通知設定を確認してください。"),
        _ => ""
    };
    public string Status
    {
        get
        {
            try { return _registered ? Trf($"Windowsの通知設定：{SettingLabel(AppNotificationManager.Default.Setting)}{DeliveryMessage}") : Tr(_status); }
            catch { return Tr("Windowsの通知設定を確認できません。"); }
        }
        private set => _status = value;
    }
    private static string SettingLabel(AppNotificationSetting setting) => setting switch
    {
        AppNotificationSetting.Enabled => Tr("有効です。"),
        AppNotificationSetting.DisabledForApplication => Tr("このアプリの通知が無効です。Windowsの通知設定で有効にしてください。"),
        AppNotificationSetting.DisabledForUser => Tr("Windowsの通知が無効です。Windowsの通知設定を確認してください。"),
        AppNotificationSetting.DisabledByGroupPolicy => Tr("管理者の設定により通知が無効です。"),
        AppNotificationSetting.Unsupported => Tr("この環境では通知を利用できません。"),
        _ => Tr("通知の利用状態を確認できません。")
    };
    public bool Initialize(bool userRequested = false)
    {
        lock (_gate)
        {
            if (_disposed || _registered) return false;
            if (_failedAt is long last && _clock.GetElapsedTime(last) < TimeSpan.FromSeconds(userRequested ? 10 : 60)) return false;
            try
            {
                _failedAt = null;
                if (!AppNotificationManager.IsSupported()) { Status = Key("この環境ではWindowsアプリ通知を利用できません。"); return false; }
                var manager = AppNotificationManager.Default;
                manager.NotificationInvoked += OnInvoked;
                try { manager.Register(); }
                catch { manager.NotificationInvoked -= OnInvoked; throw; }
                _registered = true;
                return true;
            }
            catch
            {
                _failedAt = _clock.GetTimestamp();
                Status = Key("Windows通知を登録できませんでした。通常ユーザー権限と実行環境を確認してください。");
                return false;
            }
        }
    }
    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) => Activated?.Invoke(ScheduleNotice.Read(args.Arguments));
    public Task<bool> IsAllowedAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A failed read aborts the comparison before its baseline or Windows history changes.
        return Task.FromResult(WindowsNotice.Allowed(_registered, AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled));
    }
    // Group names are limited to 16 characters on Windows.
    private static string Group(string kind) => kind switch
    {
        "unreadable.changes" => "read.changes",
        "unreadable.exam" => "read.exam",
        "unreadable.examReturn" => "read.examReturn",
        _ => kind
    };
    public async Task<bool> ContainsAsync(string kind, string fingerprint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); if (!_registered) return false;
        try { return (await AppNotificationManager.Default.GetAllAsync()).Any(n => n.Group == Group(kind) && n.Tag == WindowsNotice.Tag(fingerprint)); }
        catch { return false; }
    }
    public Task<bool> ShowAsync(string kind, string fingerprint, int count, ScheduleNotice target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); if (!_registered) return Task.FromResult(false);
        try
        {
            var title = kind switch
            {
                "changes" => Tr("時間割変更があります"),
                "unreadable.changes" => Tr("時間割変更が更新されました"),
                "exam" or "unreadable.exam" => Tr("試験時間割が更新されました"),
                _ => Tr("試験返却時間割が更新されました")
            };
            var body = kind.StartsWith("unreadable.", StringComparison.Ordinal) ? Tr("読み取れない部分があります。元のファイルを確認してください。")
                : kind == "changes" ? Trf($"{count}件の時間割変更を確認してください。") : Tr("時間割で更新内容を確認してください。");
            var builder = new AppNotificationBuilder().AddText(title).AddText(body);
            foreach (var argument in target.Arguments()) builder.AddArgument(argument.Key, argument.Value);
            var notice = builder.BuildNotification();
            notice.Tag = WindowsNotice.Tag(fingerprint); notice.Group = Group(kind);
            AppNotificationManager.Default.Show(notice);
            _delivery = notice.Id != 0 ? DeliveryState.Sent : DeliveryState.Failed;
            return Task.FromResult(notice.Id != 0);
        }
        catch { _delivery = DeliveryState.Failed; return Task.FromResult(false); }
    }
    public async Task ClearAsync(CancellationToken token)
    { token.ThrowIfCancellationRequested(); if (_registered) await AppNotificationManager.Default.RemoveAllAsync(); }
    public async Task ClearKindAsync(string kind, CancellationToken token)
    { token.ThrowIfCancellationRequested(); if (_registered) await AppNotificationManager.Default.RemoveByGroupAsync(Group(kind)); }
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (!_registered) return;
            _registered = false;
            AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
            AppNotificationManager.Default.Unregister();
        }
    }
}
