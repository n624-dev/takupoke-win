using System.Collections.Concurrent;
using Takupoke.Core;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Win.ViewModels;

// Link the real application model and selection handler. Only WinUI dispatch,
// file identity, browser launch and the OS toast boundary are replaced here.
namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        public bool HasThreadAccess => true;
        public List<DispatcherQueueTimer> Timers { get; } = [];
        public DispatcherQueueTimer CreateTimer() { var timer = new DispatcherQueueTimer(); Timers.Add(timer); return timer; }
        public bool TryEnqueue(Action action) { _queue.Enqueue(action); return true; }
        public void Drain() { while (_queue.TryDequeue(out var action)) action(); }
    }
    public sealed class DispatcherQueueTimer
    {
        public TimeSpan Interval { get; set; }
        public event Action<DispatcherQueueTimer, object>? Tick;
        public void Start() { }
        public void Stop() { }
        public void Fire() => Tick?.Invoke(this, new());
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ToggleMenuFlyoutItem
    {
        public bool IsChecked { get; set; }
        public event EventHandler? Click;
        public void Change(bool value) { IsChecked = value; Click?.Invoke(this, EventArgs.Empty); }
    }
    public sealed class ToggleSwitch
    {
        public bool IsLoaded { get; set; }
        public bool IsOn { get; set; }
        public event EventHandler? Toggled;
        public void Change(bool value) { IsOn = value; Toggled?.Invoke(this, EventArgs.Empty); }
    }
    public sealed class ComboBox
    {
        public bool IsLoaded { get; set; }
        public int SelectedIndex { get; set; }
        public string SelectedClass { get; set; } = "";
        public event EventHandler? SelectionChanged;
        public void Change() => SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
namespace Takupoke.Win.Platform
{
    /// <summary>Records what the app asks for. The language itself stays Japanese, because other tests run beside this one.</summary>
    internal static class DisplayLanguage
    {
        private static readonly AsyncLocal<List<string>?> Recorder = new();
        internal static List<string> Record() => Recorder.Value = [];
        internal static void Apply(string setting) => Recorder.Value?.Add(setting);
    }
}
namespace Takupoke.Win
{
    internal static class Program
    {
        public static Action<Uri>? ProtocolCallback { get; set; }
        public static void DrainCallbacks() { }
    }
    public sealed partial class MainWindow(AppViewModel model)
    {
        private readonly AppViewModel _model = model;
        public void BindToggle(Microsoft.UI.Xaml.Controls.ToggleSwitch control, Func<UserPreferences, bool> current,
            Func<UserPreferences, bool, UserPreferences> update) => BindPreferenceToggle(control, current, update);
        public void EditSchoolYear(string value) => SetSchoolYearDraft(value);
        public string? SchoolYearDraft => _schoolYearDraft;
        public Task SaveSchoolYear(string value) => SaveSchoolYearAsync(value);
        public void Bind<T>(Microsoft.UI.Xaml.Controls.ComboBox control, T initial,
            Func<(bool Valid, T Value)> selected, Func<UserPreferences, T, UserPreferences> update)
            => BindPreferenceSelection(control, initial, selected, update);
    }
}
namespace Takupoke.Win.Platform
{
    public sealed class BrowserAuthenticator : IDisposable
    {
        public BrowserAuthenticator(OidcClient oidc, Action<Uri>? openBrowser = null) { _ = oidc; _ = openBrowser; }
        public event Action<string>? ProgressChanged { add { } remove { } }
        public static void RegisterProtocol() { }
        public void HandleCallback(Uri uri) { }
        public void Cancel() { }
        /// <summary>A fictional sign-in for one test. Without it, signing in is an error.</summary>
        public static Func<string>? SignIn { get; set; }
        public static IReadOnlyCollection<Takupoke.Infrastructure.Api.DataSet>? Requested { get; private set; }
        public Task<string> AuthenticateAsync(IReadOnlyCollection<Takupoke.Infrastructure.Api.DataSet> kinds, CancellationToken token) { Requested = kinds; return Task.FromResult((SignIn ?? throw new InvalidOperationException("No authentication in lifecycle fixtures."))()); }
        public void Dispose() { }
    }
    public sealed class WindowsCountdownScheduler : ICountdownScheduler
    {
        // One static schedule stands for Windows, which outlives the app.
        public static bool Allowed { get; set; } = true;
        public static bool Fails { get; set; }
        public static Dictionary<CountdownReservation, CountdownNotice> Reserved { get; } = [];
        public static HashSet<CountdownReservation> History { get; } = [];
        public static void Reset() { Allowed = true; Fails = false; Reserved.Clear(); History.Clear(); }
        public WindowsCountdownScheduler(bool offline) => _ = offline;
        private static void Check() { if (Fails) throw new InvalidOperationException("Fictional Windows failure."); }
        public bool IsAllowed() { Check(); return Allowed; }
        public IReadOnlyList<CountdownReservation> Scheduled() { Check(); return Reserved.Keys.ToArray(); }
        public IReadOnlyList<CountdownReservation> Delivered() { Check(); return History.ToArray(); }
        public void Add(CountdownNotice notice) { Check(); Reserved.Add(new(notice.Tag, notice.IsPrivate), notice); }
        public void RemoveScheduled(CountdownReservation item) { Check(); Reserved.Remove(item); }
        public void RemoveDelivered(CountdownReservation item) { Check(); History.Remove(item); }
    }
    public sealed class WindowsNotifications : INotificationSink, IDisposable
    {
        public static WindowsNotifications? Latest { get; private set; }
        public static HashSet<(string Kind, string Fingerprint)> Delivered { get; } = [];
        public WindowsNotifications(TimeProvider? clock = null) => Latest = this;
        public string Status => "架空のOS通知";
        public event Action<ScheduleNotice?>? Activated;
        public void Activate(ScheduleNotice? notice) => Activated?.Invoke(notice);
        public List<ScheduleNotice> Targets { get; } = [];
        public List<string> ClearedKinds { get; } = [];
        public int Clears { get; private set; }
        public int Shows { get; private set; }
        public Func<CancellationToken, Task>? BeforeAllowed { get; set; }
        public Action? AfterAccepted { get; set; }
        public bool Enabled { get; set; } = true;
        private bool _registered;
        public bool IsRegistered => _registered;
        public bool RegistrationPending { get; private set; }
        public bool? UserRequested { get; private set; }
        public void FailRegistration() { _registered = false; RegistrationPending = true; UserRequested = null; }
        public bool Initialize(bool userRequested = false)
        {
            UserRequested = userRequested;
            RegistrationPending = false;
            return _registered = true;
        }
        public async Task<bool> IsAllowedAsync(CancellationToken token)
        { if (BeforeAllowed is not null) await BeforeAllowed(token); token.ThrowIfCancellationRequested(); return WindowsNotice.Allowed(_registered, Enabled); }
        public Task<bool> ContainsAsync(string kind, string fingerprint, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(_registered && Delivered.Contains((kind, WindowsNotice.Tag(fingerprint)))); }
        public Task<bool> ShowAsync(string kind, string fingerprint, int count, ScheduleNotice target, CancellationToken token)
        { token.ThrowIfCancellationRequested(); if (!_registered) return Task.FromResult(false); Shows++; Targets.Add(target); Delivered.Add((kind, WindowsNotice.Tag(fingerprint))); AfterAccepted?.Invoke(); return Task.FromResult(true); }
        public Task ClearAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); Clears++; Delivered.Clear(); return Task.CompletedTask; }
        public Task ClearKindAsync(string kind, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Delivered.RemoveWhere(item => item.Kind == kind); return Task.CompletedTask; }
        public void Dispose() { }
    }
}
