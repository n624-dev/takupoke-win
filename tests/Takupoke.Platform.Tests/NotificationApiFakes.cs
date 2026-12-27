// Only the Windows App SDK boundary is simulated. Tests compile the unchanged
// production WindowsNotifications class and execute its actual delivery methods.
namespace Microsoft.Windows.AppNotifications
{
    public enum AppNotificationSetting { Enabled, DisabledForApplication, DisabledForUser, DisabledByGroupPolicy, Unsupported }
    public sealed class AppNotificationActivatedEventArgs(IDictionary<string, string> arguments) : EventArgs { public IDictionary<string, string> Arguments { get; } = arguments; }
    public sealed class AppNotification { public string[] Lines { get; init; } = []; public uint Id { get; set; } public string Group { get; set; } = ""; public string Tag { get; set; } = ""; public IDictionary<string, string> Arguments { get; init; } = new Dictionary<string, string>(); }
    public sealed class AppNotificationManager
    {
        public static AppNotificationManager Default { get; private set; } = new();
        public static bool Supported { get; set; } = true;
        public static bool IsSupported() => Supported;
        public static void Reset() { Default = new(); Supported = true; }
        public bool RegistrationFails { get; set; }
        public bool ShowFails { get; set; }
        public bool Accepts { get; set; } = true;
        public bool SettingFails { get; set; }
        public bool Registered { get; private set; }
        private AppNotificationSetting _setting = AppNotificationSetting.Enabled;
        public AppNotificationSetting Setting { get => SettingFails ? throw new InvalidOperationException() : _setting; set => _setting = value; }
        public List<AppNotification> Delivered { get; } = [];
        public event Action<AppNotificationManager, AppNotificationActivatedEventArgs>? NotificationInvoked;
        public void Invoke(IDictionary<string, string> arguments) => NotificationInvoked?.Invoke(this, new(arguments));
        public int Attempts { get; private set; }
        public void Register() { Attempts++; if (RegistrationFails) throw new InvalidOperationException(); Registered = true; }
        public void Unregister() => Registered = false;
        public void Show(AppNotification notice) { if (ShowFails) throw new InvalidOperationException(); if (Accepts) { notice.Id = (uint)Delivered.Count + 1; Delivered.Add(notice); } }
        public Task<IReadOnlyList<AppNotification>> GetAllAsync() => Task.FromResult<IReadOnlyList<AppNotification>>(Delivered.ToArray());
        public Task RemoveAllAsync() { Delivered.Clear(); return Task.CompletedTask; }
        public Task RemoveByGroupAsync(string group) { Delivered.RemoveAll(n => n.Group == group); return Task.CompletedTask; }
    }
}
namespace Microsoft.Windows.AppNotifications.Builder
{
    public sealed class AppNotificationBuilder
    {
        private readonly List<string> _lines = [];
        public AppNotificationBuilder AddText(string value) { _lines.Add(value); return this; }
        public AppNotificationBuilder AddArgument(string key, string value) { _arguments[key] = value; return this; }
        private readonly Dictionary<string, string> _arguments = [];
        public Microsoft.Windows.AppNotifications.AppNotification BuildNotification() => new() { Arguments = _arguments, Lines = [.. _lines] };
    }
}
