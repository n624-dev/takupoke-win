using Microsoft.Windows.AppNotifications;
using Takupoke.Core;
using Takupoke.Win.Platform;
using Xunit;

namespace Takupoke.Platform.Tests;

public sealed class WindowsNotificationsTests : IDisposable
{
    public WindowsNotificationsTests() => AppNotificationManager.Reset();
    private static readonly ScheduleNotice Target = ScheduleNotice.Create("changes", new('a', 64), new('b', 64), [new(2032, 4, 6)]);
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
    public async Task NotificationTitleAndBodyIdentifyTheUpdate(string kind, string title, string body)
    {
        using var sink = new WindowsNotifications(); sink.Initialize();
        Assert.True(await sink.ShowAsync(kind, "fictional-fingerprint", 2, Target, default));
        Assert.Equal(new[] { title, body }, Assert.Single(AppNotificationManager.Default.Delivered).Lines);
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
        Assert.Contains("設定を確認できません", sink.Status); Assert.False(await sink.IsAllowedAsync(default));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sink.ShowAsync("exam", "x", 1, Target, cancellation.Token));
        Assert.Empty(AppNotificationManager.Default.Delivered);
    }
}
