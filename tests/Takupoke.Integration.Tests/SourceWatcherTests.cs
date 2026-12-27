using Takupoke.Infrastructure.Materials;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class SourceWatcherTests
{
    [Fact]
    public async Task ReplacingTheSameSourcePreservesAnAlreadyPendingRefresh()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-watcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var watcher = new SourceWatcher();
        try
        {
            var source = Path.Combine(root, "fictional.pdf");
            await File.WriteAllTextAsync(source, "%PDF-fictional");
            watcher.Replace([source]);
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += () => changed.TrySetResult();
            // Exercise the exact debounce entry used by real FS callbacks. Other
            // cases test actual file events; this isolates a pending replacement.
            typeof(SourceWatcher).GetMethod("Signal", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(watcher, null);
            watcher.Replace([source]);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            watcher.Replace([]);
        }
        finally { watcher.Replace([]); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UnavailableFolderDoesNotPreventOtherSelectedFilesFromReportingUpdates()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-watcher-tests-" + Guid.NewGuid().ToString("N"));
        var unavailable = Path.Combine(root, "unavailable");
        var available = Path.Combine(root, "available");
        Directory.CreateDirectory(unavailable); Directory.CreateDirectory(available);
        var source = Path.Combine(available, "fake-school-document.pdf");
        await File.WriteAllTextAsync(source, "%PDF-fake-original");
        try
        {
            // Linux exercises the actual permission error without changing Windows user ACLs.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(unavailable, UnixFileMode.None);
            using var watcher = new SourceWatcher();
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += () => changed.TrySetResult();
            watcher.Replace([Path.Combine(unavailable, "fake.pdf"), Path.Combine(root, "missing", "fake.pdf"), source]);
            await File.WriteAllTextAsync(source, "%PDF-fake-updated");
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            watcher.Replace([]);
        }
        finally
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(unavailable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SameSourceIsRegisteredAgainAfterMissingFolderRecovers()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-watcher-tests-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "recovered", "fictional.xlsx");
        using var watcher = new SourceWatcher();
        try
        {
            watcher.Replace([path]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "fictional initial");
            watcher.Replace([path]);
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Changed += () => changed.TrySetResult();
            await File.WriteAllTextAsync(path, "fictional updated");
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { watcher.Replace([]); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancelledDebounceCannotStartANewReadAfterResume()
    {
        using var watcher = new SourceWatcher();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += () => changed.TrySetResult();
        void Signal() => typeof(SourceWatcher).GetMethod("Signal", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(watcher, null);
        Signal(); watcher.CancelPending();
        await Task.Delay(TimeSpan.FromMilliseconds(2300));
        Assert.False(changed.Task.IsCompleted);
        Signal(); await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
