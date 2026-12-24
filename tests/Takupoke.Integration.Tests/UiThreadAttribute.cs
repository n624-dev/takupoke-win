using System.Collections.Concurrent;
using System.Reflection;
using Xunit.Sdk;

namespace Takupoke.Integration.Tests;

/// <summary>
/// Resumes a test and the view model it drives on one thread, as the window's thread does in the app.
/// The view model keeps its state in ordinary collections and relies on that.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class UiThreadAttribute : BeforeAfterTestAttribute
{
    private readonly ConcurrentStack<(Pump Pump, SynchronizationContext? Previous)> _running = new();
    public override void Before(MethodInfo methodUnderTest)
    {
        var pump = new Pump(); _running.Push((pump, SynchronizationContext.Current));
        SynchronizationContext.SetSynchronizationContext(pump);
    }
    public override void After(MethodInfo methodUnderTest)
    {
        if (!_running.TryPop(out var state)) return;
        SynchronizationContext.SetSynchronizationContext(state.Previous); state.Pump.Finish();
    }

    private sealed class Pump : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _work = [];
        public Pump() => new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _work.GetConsumingEnumerable()) callback(state);
        }) { IsBackground = true, Name = "Fictional window thread" }.Start();
        public override void Post(SendOrPostCallback d, object? state)
        {
            try { _work.Add((d, state)); }
            // Work that outlives its test has no window thread left to return to.
            catch (InvalidOperationException) { ThreadPool.QueueUserWorkItem(_ => d(state)); }
        }
        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
        public override SynchronizationContext CreateCopy() => this;
        public void Finish() => _work.CompleteAdding();
    }
}
