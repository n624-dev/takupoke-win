using Microsoft.Windows.AppNotifications;
using Takupoke.Core;
using Takupoke.Win.Platform;
using Xunit;

namespace Takupoke.Platform.Tests;

public sealed class WindowsNotificationsTests : IDisposable
{
    public WindowsNotificationsTests() => AppNotificationManager.Reset();
    private static readonly ScheduleNotice Target = ScheduleNotice.Create("changes", new('a', 64), new('b', 64), [new(2032, 4, 6)]);
    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 10)]
    public async Task FailedRegistrationRecoversOnceAfterCooldownAndStopsAtDisposal(bool userRequested, int delay)
    {
        var manager = AppNotificationManager.Default;
        var clock = new Clock();
        using var sink = new WindowsNotifications(clock);
        var opened = 0;
        sink.Activated += _ => opened++;
        manager.RegistrationFails = true;
        sink.Initialize();
        Assert.True(sink.RegistrationPending);
        Assert.False(sink.IsRegistered);
        manager.Invoke(Target.Arguments().ToDictionary(pair => pair.Key, pair => pair.Value));
        Assert.Equal(0, opened);
        clock.Seconds = delay - 1;
        sink.Initialize(userRequested);
        Assert.Equal(1, manager.Attempts);
        clock.Seconds++;
        manager.RegistrationFails = false;
        Parallel.For(0, 8, _ => { sink.Initialize(userRequested); });
        Assert.Equal(2, manager.Attempts);
        Assert.False(sink.RegistrationPending);
        Assert.True(sink.IsRegistered);
        Assert.Contains("有効です。", sink.Status);
        Assert.True(await sink.IsAllowedAsync(default));
        Assert.True(await sink.ShowAsync("changes", "fictional-fingerprint", 1, Target, default));
        manager.Invoke(Assert.Single(manager.Delivered).Arguments);
        Assert.Equal(1, opened);
        sink.Dispose();
        clock.Seconds += 60;
        sink.Initialize();
        Assert.False(manager.Registered);
        Assert.Equal(2, manager.Attempts);
    }

    [Fact]
    public async Task ADeliveredNoticeCarriesItsTargetBackWhenItIsOpened()
    {
        using var sink = new WindowsNotifications(); sink.Initialize();
        ScheduleNotice? opened = null; var count = 0; sink.Activated += notice => { opened = notice; count++; };
        Assert.True(await sink.ShowAsync("changes", "fictional-fingerprint", 1, Target, default));
        AppNotificationManager.Default.Invoke(Assert.Single(AppNotificationManager.Default.Delivered).Arguments);
        Assert.Equal((Target.Kind, Target.Document, Target.Selection), (opened!.Kind, opened.Document, opened.Selection)); Assert.Equal(Target.Days, opened.Days);
        // A notice of an earlier version only says where to go.
        AppNotificationManager.Default.Invoke(new Dictionary<string, string> { ["destination"] = "timetable" });
        Assert.Null(opened); Assert.Equal(2, count);
    }
    [Theory]
    [InlineData("changes", "時間割変更があります", "2件の時間割変更を確認してください。")]
    [InlineData("exam", "試験時間割が更新されました", "時間割で更新内容を確認してください。")]
    [InlineData("examReturn", "試験返却時間割が更新されました", "時間割で更新内容を確認してください。")]
    [InlineData("unreadable.changes", "時間割変更が更新されました", "読み取れない部分があります。元のファイルを確認してください。")]
    [InlineData("unreadable.exam", "試験時間割が更新されました", "読み取れない部分があります。元のファイルを確認してください。")]
    [InlineData("unreadable.examReturn", "試験返却時間割が更新されました", "読み取れない部分があります。元のファイルを確認してください。")]
    public async Task NotificationTitleAndBodyIdentifyTheUpdate(string kind, string title, string body)
    {
        using var sink = new WindowsNotifications(); sink.Initialize();
        Assert.True(await sink.ShowAsync(kind, "fictional-fingerprint", 2, Target, default));
        Assert.Equal(new[] { title, body }, Assert.Single(AppNotificationManager.Default.Delivered).Lines);
        Assert.True(await sink.ContainsAsync(kind, "fictional-fingerprint", default));
        await sink.ClearKindAsync(kind, default);
        Assert.Empty(AppNotificationManager.Default.Delivered);
    }
    public void Dispose() => AppNotificationManager.Reset();
    [Fact]
    public async Task RealDeliverySuccessRemainsInStatusWhileTheOsSettingIsReadAgain()
    {
        using var sink = new WindowsNotifications(); sink.Initialize();
        Assert.DoesNotContain("送信しました", sink.Status);
        Assert.True(await sink.ShowAsync("changes", "fictional-fingerprint", 1, Target, default));
        Assert.Contains("Windows通知を送信しました。", sink.Status);
        Assert.Contains("有効です。", sink.Status);
        Assert.True(await sink.ContainsAsync("changes", "fictional-fingerprint", default));
        AppNotificationManager.Default.Setting = AppNotificationSetting.DisabledForApplication;
        Assert.Contains("このアプリの通知が無効", sink.Status);
        Assert.Contains("Windows通知を送信しました。", sink.Status);
        Assert.False(await sink.IsAllowedAsync(default));
        await sink.ClearKindAsync("changes", default);
        Assert.False(await sink.ContainsAsync("changes", "fictional-fingerprint", default));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeliveryRejectionOrExceptionIsDisplayedAndSuccessReplacesIt(bool exception)
    {
        using var sink = new WindowsNotifications(); sink.Initialize();
        AppNotificationManager.Default.ShowFails = exception;
        AppNotificationManager.Default.Accepts = false;
        Assert.False(await sink.ShowAsync("exam", "fictional-fingerprint", 1, Target, default));
        Assert.Contains("通知を送信できませんでした。", sink.Status);
        AppNotificationManager.Default.ShowFails = false; AppNotificationManager.Default.Accepts = true;
        Assert.True(await sink.ShowAsync("exam", "fictional-fingerprint", 1, Target, default));
        Assert.DoesNotContain("送信できませんでした", sink.Status);
        Assert.Contains("送信しました", sink.Status);
    }
    [Fact]
    public async Task UnsupportedAndFailedRegistrationStayVisibleAndCannotDeliver()
    {
        AppNotificationManager.Supported = false;
        using (var sink = new WindowsNotifications())
        { sink.Initialize(); Assert.Contains("利用できません", sink.Status); Assert.False(await sink.ShowAsync("exam", "x", 1, Target, default)); }
        AppNotificationManager.Supported = true; AppNotificationManager.Default.RegistrationFails = true;
        using var failed = new WindowsNotifications(); failed.Initialize();
        Assert.Contains("登録できませんでした", failed.Status);
        Assert.False(await failed.ShowAsync("exam", "x", 1, Target, default));
    }
    [Fact]
    public async Task SettingReadFailureAndCancellationKeepTheirOwnFailureBehavior()
    {
        using var sink = new WindowsNotifications(); sink.Initialize();
        AppNotificationManager.Default.SettingFails = true;
        Assert.Contains("設定を確認できません", sink.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sink.IsAllowedAsync(default));
        AppNotificationManager.Default.SettingFails = false;
        Assert.True(await sink.IsAllowedAsync(default));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sink.ShowAsync("exam", "x", 1, Target, cancellation.Token));
        Assert.Empty(AppNotificationManager.Default.Delivered);
    }
}
