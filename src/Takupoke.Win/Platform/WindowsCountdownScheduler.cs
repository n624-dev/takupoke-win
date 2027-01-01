using System.Security;
using Microsoft.Win32;
using Takupoke.Core;
using Takupoke.Infrastructure.Notifications;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Takupoke.Win.Platform;

/// <summary>Reservations kept by Windows, so they appear while the app is closed.
/// Windows drops a reservation when the PC stays off for more than five minutes after its time.</summary>
public sealed class WindowsCountdownScheduler(bool offline = false) : ICountdownScheduler
{
    // The Windows App SDK cannot schedule notices. The installed app has no package identity,
    // so it registers a name of its own for the Windows API that can.
    private const string AppId = "jp.n624.takupoke.win.countdown";
    private const string RegistryPath = @"Software\Classes\AppUserModelId\" + AppId;
    private const string PublicGroup = "countdown", PrivateGroup = "countdown-class";
    private ToastNotifier? _notifier;

    private ToastNotifier Notifier
    {
        get
        {
            if (_notifier is not null) return _notifier;
            if (DesktopIntegration.HasPackageIdentity) return _notifier = ToastNotificationManager.CreateToastNotifier();
            using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                key.SetValue("DisplayName", Tr("たくポケ"));
                key.SetValue("IconUri", Path.Combine(AppContext.BaseDirectory, "Assets", "takupoke.png"));
            }
            return _notifier = ToastNotificationManager.CreateToastNotifier(AppId);
        }
    }
    private static string Group(bool isPrivate) => isPrivate ? PrivateGroup : PublicGroup;
    private static bool Owned(string group) => group is PublicGroup or PrivateGroup;

    public bool IsAllowed()
    {
        if (offline) return false;
        try { return Notifier.Setting == NotificationSetting.Enabled; }
        // A new unpackaged name has no setting until its first notice. A failed read must
        // never authorize replacing an existing schedule or clearing its history.
        catch (Exception error) when (!DesktopIntegration.HasPackageIdentity && error.HResult == unchecked((int)0x80070490))
        {
            if (Scheduled().Count != 0 || Delivered().Count != 0) throw;
            return true;
        }
    }
    private static CountdownReservation Reservation(string tag, string group, XmlDocument content)
    {
        // Older public tags were opaque. Their launch link still distinguishes school exams
        // from fixed reminders, which must be withdrawn when their item is deleted.
        var school = group == PublicGroup && !tag.StartsWith('r')
            && Uri.TryCreate(content.DocumentElement.GetAttribute("launch"), UriKind.Absolute, out var link)
            && CountdownLink.TryRead(link, out var id, out _) && id == CountdownAutomatic.Identity;
        return new(tag, group == PrivateGroup, school);
    }
    public IReadOnlyList<CountdownReservation> Scheduled() => offline ? [] : Notifier.GetScheduledToastNotifications()
        .Where(toast => Owned(toast.Group)).Select(toast => Reservation(toast.Tag, toast.Group, toast.Content)).ToArray();
    public IReadOnlyList<CountdownReservation> Delivered() => offline ? [] : (DesktopIntegration.HasPackageIdentity
            ? ToastNotificationManager.History.GetHistory() : ToastNotificationManager.History.GetHistory(AppId))
        .Where(toast => Owned(toast.Group)).Select(toast => Reservation(toast.Tag, toast.Group, toast.Content)).ToArray();
    public void Add(CountdownNotice notice)
    {
        var document = new XmlDocument();
        document.LoadXml("<toast activationType=\"protocol\" launch=\"" + SecurityElement.Escape(CountdownLink.For(notice.Id, notice.TargetKey).AbsoluteUri)
            + "\"><visual><binding template=\"ToastGeneric\"><text>" + SecurityElement.Escape(Printable(notice.Title))
            + "</text><text>" + SecurityElement.Escape(notice.Body) + "</text></binding></visual></toast>");
        Notifier.AddToSchedule(new ScheduledToastNotification(document, notice.FireAt) { Tag = notice.Tag, Group = Group(notice.IsPrivate) });
    }
    // A name typed by the user can hold characters that XML does not allow.
    private static string Printable(string value) => string.Concat(value.EnumerateRunes()
        .Where(rune => !System.Text.Rune.IsControl(rune) && rune.Value is not (0xFFFE or 0xFFFF)).Select(rune => rune.ToString()));
    public void RemoveScheduled(CountdownReservation item)
    {
        foreach (var toast in Notifier.GetScheduledToastNotifications().Where(t => t.Tag == item.Tag && t.Group == Group(item.IsPrivate)))
            Notifier.RemoveFromSchedule(toast);
    }
    public void RemoveDelivered(CountdownReservation item)
    {
        if (DesktopIntegration.HasPackageIdentity) ToastNotificationManager.History.Remove(item.Tag, Group(item.IsPrivate));
        else ToastNotificationManager.History.Remove(item.Tag, Group(item.IsPrivate), AppId);
    }
    /// <summary>Called by the uninstaller, so no reservation outlives the app.</summary>
    internal static void Unregister()
    {
        if (DesktopIntegration.HasPackageIdentity) return;
        new CountdownReservations(new WindowsCountdownScheduler()).Clear();
        Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
    }
}
