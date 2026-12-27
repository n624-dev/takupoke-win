namespace Takupoke.Infrastructure.Materials;

/// <summary>Watches only the explicitly registered filenames. Notifications trigger the same serialized refresh as periodic checks.</summary>
public sealed class SourceWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _debounce;
    private bool _disposed;
    public event Action? Changed;
    private readonly Dictionary<string, object> _registering = new(StringComparer.OrdinalIgnoreCase);
    public void Replace(IEnumerable<string> paths, bool background = false)
    {
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var work = new List<(string Path, object Request)>();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (selected.Count == 0) CancelPending();
            foreach (var path in _registering.Keys.Where(path => !selected.Contains(path)).ToArray()) _registering.Remove(path);
            foreach (var path in _watchers.Keys.Where(path => !selected.Contains(path)).ToArray())
            {
                var watcher = _watchers[path]; _watchers.Remove(path);
                if (background) _ = Task.Run(watcher.Dispose); else watcher.Dispose();
            }
            // Preserve the pending debounce when the same source is selected again.
            foreach (var path in selected.Where(path => !_watchers.ContainsKey(path) && !_registering.ContainsKey(path)))
            {
                var request = new object();
                _registering[path] = request;
                work.Add((path, request));
            }
        }
        foreach (var (path, request) in work)
            if (background) _ = Task.Run(() => Register(path, request)); else Register(path, request);
    }

    // A cloud folder can stall even during Directory.Exists. Never hold the callback lock while opening it.
    private void Register(string path, object request)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            var parent = Path.GetDirectoryName(path); var name = Path.GetFileName(path);
            if (parent is null || !Directory.Exists(parent) || name.Length == 0) return;
            watcher = new FileSystemWatcher(parent, name)
            { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
            watcher.Changed += OnChanged; watcher.Created += OnChanged; watcher.Deleted += OnChanged; watcher.Renamed += OnChanged;
            watcher.Error += (sender, _) =>
            {
                lock (_gate)
                {
                    if (_disposed || !_watchers.TryGetValue(path, out var owner) || !ReferenceEquals(owner, sender)) return;
                    _watchers.Remove(path); owner.Dispose(); Signal();
                }
            };
            watcher.EnableRaisingEvents = true;
            lock (_gate)
            {
                if (_disposed || _registering.GetValueOrDefault(path) != request) return;
                _watchers.Add(path, watcher); watcher = null;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { /* Periodic and manual reads still report source failures. */ }
        finally
        {
            lock (_gate) if (_registering.GetValueOrDefault(path) == request) _registering.Remove(path);
            watcher?.Dispose();
        }
    }
    private void OnChanged(object sender, FileSystemEventArgs args)
    {
        lock (_gate) { if (!_disposed && _watchers.Values.Any(owner => ReferenceEquals(owner, sender))) Signal(); }
    }
    private void Signal()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _debounce?.Dispose();
            var request = ++_generation;
            _debounce = new Timer(_ =>
            {
                lock (_gate) if (!_disposed && request == _generation) Changed?.Invoke();
            }, null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
        }
    }
    private long _generation;
    public void CancelPending()
    {
        lock (_gate) { _generation++; _debounce?.Dispose(); _debounce = null; }
    }
    private void Clear()
    { CancelPending(); _registering.Clear(); foreach (var watcher in _watchers.Values) watcher.Dispose(); _watchers.Clear(); }
    public void Dispose() { lock (_gate) { _disposed = true; Clear(); } }
}
