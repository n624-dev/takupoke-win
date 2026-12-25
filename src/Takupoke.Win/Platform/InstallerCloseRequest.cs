using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Takupoke.Win.Platform;

/// <summary>
/// An installer asks a running app to end through Windows' Restart Manager. The request arrives as the end of the
/// session, not as the closing of a window, which only hides the app while it stays in the notification area.
/// </summary>
public sealed class InstallerCloseRequest : IDisposable
{
    private const uint EndSession = 0x0016;
    private const nint CloseApp = 1;
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly Action _requested;
    /// <param name="requested">Runs inside the window procedure, so it must only queue the exit.</param>
    public InstallerCloseRequest(nint window, Action requested)
    {
        _window = window; _requested = requested; _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, 2, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private nint WindowProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        try { if (message == EndSession && wparam != 0 && (lparam & CloseApp) != 0) _requested(); }
        catch { /* Managed exceptions must not cross the native callback boundary. */ }
        return DefSubclassProc(window, message, wparam, lparam);
    }
    public void Dispose() => RemoveWindowSubclass(_window, _callback, 2);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProc(nint window, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wparam, nint lparam);
}
