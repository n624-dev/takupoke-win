using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Takupoke.Win.UITests;

internal static partial class Program
{
    // INPUT's union is as large as MOUSEINPUT. Keep its native pointer alignment.
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePacket
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, ref MousePacket input, int size);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out StoreCaptureBounds rect);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int capacity);

    private static void SendWeekMouse(uint flags, int x = 0, int y = 0)
    {
        var packet = new MousePacket { Mouse = new MouseInput { X = x, Y = y, Flags = flags } };
        if (SendInput(1, ref packet, Marshal.SizeOf<MousePacket>()) != 1)
            throw new InvalidOperationException($"SendInput flags={flags:X} error={Marshal.GetLastPInvokeError()}");
    }

    private static void MoveWeekPointer(Point point)
    {
        var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
        if (!screen.Contains(point)) throw new InvalidOperationException($"Pointer outside desktop: {point} {screen}");
        // Aim inside the physical pixel. Absolute, virtual desktop, no coalescing, move.
        static int Pixel(int offset, int size) => (int)((offset + 0.5) * 65536 / size);
        const uint absolute = 0x8000, virtualDesktop = 0x4000, noCoalesce = 0x2000, move = 0x0001;
        SendWeekMouse(absolute | virtualDesktop | noCoalesce | move, Pixel(point.X - screen.Left, screen.Width), Pixel(point.Y - screen.Top, screen.Height));
    }

    private static bool WeekWindowAt(Point point)
    {
        var main = _process!.MainWindowHandle;
        return main != 0 && GetForegroundWindow() == main && GetAncestor(WindowFromPoint(point), 2) == main;
    }

    private static void LogWeekWindows(string stage, Point point, bool children = false)
    {
        static string Describe(nint handle)
        {
            if (handle == 0) return "none";
            var name = new StringBuilder(256);
            GetClassName(handle, name, name.Capacity);
            GetWindowThreadProcessId(handle, out var pid);
            GetWindowRect(handle, out var rect);
            return $"{handle:X}/{name} pid={pid} rect={rect.Left},{rect.Top},{rect.Right},{rect.Bottom} visible={IsWindowVisible(handle)} enabled={IsWindowEnabled(handle)}";
        }
        var main = _process!.MainWindowHandle;
        Console.WriteLine($"Synthetic week {stage}: cursor={System.Windows.Forms.Cursor.Position} main={Describe(main)} foreground={Describe(GetForegroundWindow())} at={point} {Describe(WindowFromPoint(point))}");
        if (children && main != 0)
            EnumChildWindows(main, (child, _) => { Console.WriteLine("Synthetic week child: " + Describe(child)); return true; }, 0);
    }

    // Diagnostic moves never click, scroll, or satisfy the layer assertion.
    private static void ProbeWeekPointer(string stage, string id)
    {
        try
        {
            var button = Find(id);
            if (button is null || button.Current.BoundingRectangle.IsEmpty || !TryMeasuredPageBounds(out var viewport))
            {
                Console.WriteLine($"Synthetic week {stage}: {id} unavailable");
                return;
            }
            var bounds = button.Current.BoundingRectangle;
            var center = new Point((int)(bounds.Left + bounds.Width / 2), (int)(bounds.Top + bounds.Height / 2));
            LogWeekWindows(stage, center, true);
            if (!viewport.Contains(center.X, center.Y) || !WeekWindowAt(center))
            {
                Console.WriteLine($"Synthetic week {stage}: skipped {id} bounds={bounds} viewport={viewport} enabled={button.Current.IsEnabled} status={button.Current.ItemStatus}");
                return;
            }
            MoveWeekPointer(new Point((int)bounds.Left - 8, center.Y));
            Thread.Sleep(80);
            var outside = button.Current.ItemStatus;
            MoveWeekPointer(center);
            Thread.Sleep(150);
            var hit = AutomationElement.FromPoint(new System.Windows.Point(center.X, center.Y));
            Console.WriteLine($"Synthetic week {stage}: {id} bounds={bounds} enabled={button.Current.IsEnabled} outside={outside} center={button.Current.ItemStatus} cursor={System.Windows.Forms.Cursor.Position} hit={hit?.Current.ControlType.ProgrammaticName} root={Find("page-scroller")?.Current.ItemStatus}");
        }
        catch (Exception error) { Console.WriteLine($"Synthetic week {stage}: {error.Message}"); }
    }
}
