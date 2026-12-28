using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Materials;
using Takupoke.Win.Platform;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Win.UITests;

internal static partial class Program
{
    private static string ReadProbe(string path) => ProbeFile.Read(path);
    private static void WriteProbe(string path, string value) => ProbeFile.Write(path, value);
    private static void CheckAuthentication(string executable, string root)
    {
        var mode = Path.Combine(root, "offline-auth-mode.txt"); var state = Path.Combine(root, "offline-auth-state.txt");
        var tokenRequests = Path.Combine(root, "offline-token-requests.txt"); var privateRequests = Path.Combine(root, "offline-private-requests.txt");
        const string commandPath = @"Software\Classes\jp.n624.takupoke.win\shell\open\command";
        using var existing = Registry.CurrentUser.OpenSubKey(commandPath);
        var previous = existing?.GetValue("") as string;
        var packagedProtocol = Environment.GetEnvironmentVariable("TAKUPOKE_TEST_PACKAGED_PROTOCOL") == "1";
        if (packagedProtocol)
            Require(previous is null, "The installed MSIX protocol test has no per-user command override.");
        else
        {
            using (var command = Registry.CurrentUser.CreateSubKey(commandPath)) command.SetValue("", "\"" + Path.GetFullPath(executable) + "\" \"----ms-protocol:%1\"");
            using (var scheme = Registry.CurrentUser.CreateSubKey(@"Software\Classes\jp.n624.takupoke.win")) scheme.SetValue("URL Protocol", "");
        }
        try
        {
            File.Delete(tokenRequests); File.Delete(privateRequests);
            WriteProbe(mode, "fail"); File.Delete(state);
            Invoke("settings-account");
            Wait(() => Find("page-account") is not null && Find("update-account")?.Current.IsEnabled == true
                && Find("shared-status-Links")?.Current.Name == "要確認", "automatic public check failed");
            Require(!File.Exists(state) && !File.Exists(tokenRequests), "Automatic downloads require no callback.");
            Invoke("update-account");
            Wait(() => File.Exists(state) && Visible("cancel-operation"), "authentication waits for an OS callback");
            var attemptState = ReadProbe(state);
            Require(Find("shared-details-Links")?.Current.IsEnabled == true, "Saved data details remain available while authenticating.");
            Invoke("shared-details-Links"); Invoke(ByName("閉じる"));
            SendCallback(executable, OidcClient.RedirectUri + "?code=fake-code&state=forged", shell: false);
            Require(Visible("cancel-operation") && !File.Exists(tokenRequests), "An unmatched callback neither completes authentication nor exchanges a token.");
            SendCallback(executable, OidcClient.RedirectUri + "?code=fake-code&state=" + attemptState, shell: false);
            Wait(() => Find("update-account")?.Current.IsEnabled == true && !Visible("cancel-operation"), "Legacy raw-URI launch ends authentication after token failure");
            Require(ReadProbe(tokenRequests) == "1" && !File.Exists(privateRequests), "Token failure cannot download school data.");
            const string failure = "学校アカウントの認証を完了できませんでした。";
            Wait(() => Find("account-update-error")?.Current.Name == failure, "authentication failure is visible on the account screen");
            if (WaitElement("account-update-error").TryGetCurrentPattern(System.Windows.Automation.ScrollItemPattern.Pattern, out var scroll))
                ((System.Windows.Automation.ScrollItemPattern)scroll).ScrollIntoView();
            Wait(() => FooterHidden() && Shows(failure), "The visible account warning replaces the duplicate footer");
            Invoke("back-settings");
            Wait(() => Find("page-settings") is not null && ResultVisible(failure),
                "An error outside the current page still appears in the footer");
            Capture("New-offscreen-failure");
            Navigate("links");
            Wait(() => Find("links-retry") is not null && Find("link-fake-study") is not null, "The link warning and the saved links remain visible together");
            Wait(() => Shows("学内限定のリンクを取得できませんでした。 保存済みの一覧を表示しています。"),
                "The campus warning remains visible with cached links");
            Capture("New-links-failed-update");
            // Leave the inline warning before the five-second result expires, then watch it expire.
            Navigate("settings");
            Wait(() => ResultVisible(failure), "The same unexpired error returns outside the links page");
            Wait(FooterHidden, "failure footer disappears after a short interval");
            Capture("New-expired-failure");
            Navigate("links");
            RequireOrder("Link update failure", "links-retry", "link-fake-study");
            WriteProbe(mode, "hold");
            Invoke("links-retry");
            Wait(() => Find("links-retry") is null && Find("link-fake-study") is not null && !File.Exists(privateRequests), "Retry downloads links without authentication.");
            Navigate("settings"); Invoke("settings-account"); WaitElement("page-account");
            // Opening the page can trigger a second render for the feed check. Its heading is created
            // before the error panel, and the footer is already hidden during the transition.
            Wait(() => FooterHidden() && Find("update-account")?.Current.IsEnabled == true
                && Find("account-update-error")?.Current.Name == failure,
                "The expired error does not reopen the footer on the account page");
            Require(FooterHidden() && Find("account-update-error")?.Current.Name == failure, "The account failure remains available after the transient footer disappears.");
            Wait(() => Find("shared-details-Links")?.Current.IsEnabled == true, "The account screen stays usable after the footer disappears.");
            WriteProbe(mode, "hold"); File.Delete(state);
            Invoke("update-account");
            Wait(() => File.Exists(state) && Visible("cancel-operation"), "retry creates a fresh authentication attempt");
            attemptState = ReadProbe(state);
            SendCallback(executable, OidcClient.RedirectUri + "?code=fake-code&state=" + attemptState, shell: true);
            Wait(() => ReadProbe(tokenRequests) == "2", "Windows protocol launch reaches token exchange");
            Require(Find("operation-status")?.Current.Name.Contains("認証情報を確認", StringComparison.Ordinal) == true, "Progress identifies token verification rather than a stale refresh result.");
            Invoke("back-settings");
            Wait(() => Find("page-settings") is not null && Find("settings-materials")?.Current.IsEnabled == true && Find("settings-help")?.Current.IsEnabled == true, "Settings navigation stays usable during token exchange");
            Require(SavedMainColor(Path.Combine(root, "preferences.json")) == "purple",
                "The rapid color-return scenario starts from the previously saved purple.");
            SelectMainColor("green", Path.Combine(root, "preferences.json"));
            SelectMainColor("purple", Path.Combine(root, "preferences.json"));
            Wait(() => ReadProbe(tokenRequests) == "2" && Visible("cancel-operation")
                && Find("operation-status")?.Current.Name.Contains("認証情報を確認", StringComparison.Ordinal) == true,
                "the pending token exchange is reflected after preference rendering");
            var pendingCancel = Find("cancel-operation");
            Console.WriteLine($"Synthetic pending exchange: requests={ReadProbe(tokenRequests)}, "
                + $"cancelExists={pendingCancel is not null}, cancelOffscreen={pendingCancel?.Current.IsOffscreen}");
            Require(ReadProbe(tokenRequests) == "2" && Visible("cancel-operation"), "Local preferences save without completing or canceling the pending token exchange.");
            Invoke("settings-help"); Wait(() => Find("page-help") is not null, "help is readable during token exchange");
            Invoke("back-settings"); Invoke("settings-account");
            WriteProbe(mode, "success");
            Wait(() => Find("update-account")?.Current.IsEnabled == true && !Visible("cancel-operation"), "Validated fake authentication completes downloads and releases the UI");
            Wait(() => ResultVisible(), "The successful download result appears in the footer");
            Require(ReadProbe(privateRequests) == "1", "Only lesson times require the verified token.");
            foreach (var kind in new[] { DataSet.Links, DataSet.Syllabus, DataSet.Times }) Require(Find("shared-status-" + kind)?.Current.Name == "取得済み", "Each independently saved dataset shows acquired status.");
            Wait(FooterHidden, "success footer automatically hides");
            WriteProbe(Path.Combine(root, "offline-auth-revision.txt"), new string('C', 43));
            WriteProbe(mode, "hold"); File.Delete(state);
            Invoke("update-account"); Wait(() => File.Exists(state) && Visible("cancel-operation"), "another update is cancellable");
            SendCallback(executable, OidcClient.RedirectUri + "?code=fake-code&state=" + ReadProbe(state), shell: true);
            Wait(() => ReadProbe(tokenRequests) == "3", "cancellation test reaches token exchange");
            Invoke("cancel-operation");
            Wait(() => Find("update-account")?.Current.IsEnabled == true && !Visible("cancel-operation"), "canceling token exchange releases the UI");
            Wait(() => ResultVisible(), "Canceling shows a dismissible result");
            var dismissal = Stopwatch.StartNew();
            Invoke("dismiss-status");
            Wait(FooterHidden, "Dismiss hides the result and all footer controls");
            Require(dismissal.Elapsed < TimeSpan.FromSeconds(2), "The result footer can be dismissed immediately.");
            Require(ReadProbe(privateRequests) == "1", "Cancellation preserves previous data and starts no private downloads.");
            foreach (var kind in new[] { DataSet.Links, DataSet.Syllabus, DataSet.Times }) Require(Find("shared-status-" + kind)?.Current.Name == "取得済み", "Canceled authentication retains all prior datasets.");
            Invoke("back-settings");
        }
        finally
        {
            File.Delete(mode); File.Delete(state); File.Delete(Path.Combine(root, "offline-auth-revision.txt"));
            if (!packagedProtocol)
            {
                if (previous is not null) { using var command = Registry.CurrentUser.CreateSubKey(commandPath); command.SetValue("", previous); }
                else Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\jp.n624.takupoke.win", false);
            }
        }
    }
    private static void SendCallback(string executable, string callback, bool shell)
    {
        var info = shell ? new ProcessStartInfo(callback) { UseShellExecute = true } : new ProcessStartInfo(Path.GetFullPath(executable)) { UseShellExecute = false };
        if (!shell) info.ArgumentList.Add(callback);
        using var redirect = Process.Start(info);
        if (!shell && (redirect is null || !redirect.WaitForExit(10000) || redirect.ExitCode != 0)) throw new InvalidOperationException("The synthetic callback process did not redirect successfully.");
    }
}
